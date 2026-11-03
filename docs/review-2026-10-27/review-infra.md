# Review — src/Aqsat.Infrastructure (dead code + defects)

Reviewer: review-infra. Scope: `src/Aqsat.Infrastructure/**` (Persistence, Jobs, Payments, ApiIr, Portal,
Risk, Security, Auth, Platform, Updater, Backup, Concurrency, Numbering, Seed, Stats, Monitoring) plus
matching tests under `tests/Aqsat.UnitTests`. Migrations reviewed only where a finding references one.
Read-only: no source file was modified.

Legend: `file:line` = the primary defect site. Severity: P0 tenant/data-loss, P1 money or core-warning
breakage, P2 rule violation with operational impact, P3 hygiene.

---

## P1

### INF-01 | P1 | Jobs / SMS reminders | src/Aqsat.Infrastructure/Jobs/SmsReminderJob.cs:128-141 | A missed "day-0" reminder is never sent: the catch-up logic uses `0` (the default of `DefaultIfEmpty().Min()`) as its "nothing missed" sentinel, which collides with the legitimate offset value `0`.

Defect: `var missed = offsets.Where(o => o > daysUntilDue && !sentOffsets.Contains(o)).DefaultIfEmpty().Min(); if (missed == 0) continue;` — when the only unsent, already-passed offset is `0`, `missed` is `0` and the loop `continue`s, so that reminder is skipped forever.

Failure mode: agency uses the default `ReminderDaysBefore = "7,3,0"`. The host is down/deploying on the
due-date morning (or the process dies before that day's run), so the `0` row is never written. Every
later run takes the `!offsets.Contains(daysUntilDue)` branch, computes `missed = 0`, and skips. The
customer is never reminded on the single most urgent day — exactly the "early-warning system" the
product exists for — and the reminder is never retried (the catch-up comment at lines 121-127 claims
precisely this case is fixed). Same for any agency whose `ReminderDaysBefore` contains `0` (the default).

Evidence: `offsets` is `HashSet<int>` from `ParseOffsets` (lines 215-221); `DefaultIfEmpty()` on
`IEnumerable<int>` yields `0`; `Min()` of that is `0`; the guard `if (missed == 0)` therefore treats a
real `0`-offset as "no catch-up". No test covers this path — `SmsReminderJobTests` only exercises the
exact-offset 7 → 3 windows (`SmsReminderJobTests.cs:97-131`).

Fix: use `int? missed = offsets.Where(...).Select(o => (int?)o).DefaultIfEmpty().Min(); if (missed is null) continue; offset = missed.Value;`
(and add a test: run at `daysUntilDue == -1` with offset `0` never sent).

Confidence: high.

### INF-02 | P1 | Payments / portal | src/Aqsat.Infrastructure/Portal/InstallmentPaymentLinkService.cs:159-167, 267-268, 292-298 | Money can be captured by the PSP while the recorded allocation is zero: the amount is snapshotted *before* the redirect, and the remainder is silently dropped instead of carried forward (rule 22).

Defect: `var amount = installment.Balance;` is read at line 167, the customer is redirected, and only on
return (possibly minutes later) does `SettleInstallmentAsync` do `var applied = Math.Min(settledAmount, installment.Balance);`,
then write `Payment.Amount = settledAmount` with `PaymentAllocation.Amount = applied`. If the balance
shrank in the meantime, `applied` becomes `0` (or smaller); the captured surplus is never allocated to
any installment and is not carried forward.

Failure mode: agent records the customer's cash/cheque payment for installment #3 at the counter while
the same customer completes a real-PSP payment for #3 on the portal (the documented 30-minute charge
window, `GatewayPaymentCoordinator.cs:94`). The customer's card is charged; the settlement writes a
`Payment` of N toman with a 0-riyal allocation, `installment.PaidAmount += 0`, and nothing is credited
to installment #4 either. The customer has paid and the debt still shows as due — and `Payment.Amount >
Σ PaymentAllocation.Amount` breaks the allocation invariant the reversal path (and any per-installment
reconciliation) relies on.

Evidence: lines 159-167 read the balance before `ChargeAsync` (line 206); lines 267-268 recompute
`applied` on a re-read of the same tracked installment; the comment at 265-266 admits the "remainder
stays unallocated" design but only guards the harmless over-capture case. `PaymentReversalService`
(line 34) subtracts only allocations, so the unallocated remainder is unrecoverable there too.

Fix: after a successful verify, re-read the balance and either (a) throw/flag for manual review when it
changed, or (b) allocate the surplus across the customer's next open installments via the same
`PaymentAllocator` the agent path uses; never write an allocation of 0.

Confidence: high on the code path, medium on frequency (requires a concurrent payment during a real-PSP redirect).

### INF-03 | P1 | Jobs | src/Aqsat.Infrastructure/Jobs/AgencyCommissionBackfillJob.cs:26-45, 54-57 | The batch loop re-queries by "has no commission entries yet", so a policy that can never get entries keeps matching and the `do/while` never terminates when a full batch of such rows exists.

Defect: the loop's exit condition is `processedThisBatch == BatchSize`, and the query is
`Policies.Where(p => p.AgencyCommissionPercent != null && p.InstallmentCount > 0).Where(p => !AgencyCommissionEntries.Any(e => e.PolicyId == p.Id)).OrderBy(p => p.Id).Take(500)`
— it always restarts from the *first* 500 matching rows. `BackfillPolicyAsync` returns without adding
anything when `installments.Count == 0` (line 54-57), so those rows stay matched forever.

Failure mode: ≥500 policies with `InstallmentCount > 0` but no visible `Installment` rows (e.g. their
installments were soft-deleted by a schedule regeneration or the "clear agency data" tool, or
`InstallmentCount` was imported without a schedule) → the job spins forever, pinning a Hangfire worker
and the recurring-job queue, and can be retried endlessly by Hangfire after redeploy. `Enqueued` from
`Program.cs:508`.

Evidence: no keyset/last-processed cursor; `OrderBy(p => p.Id)` always yields the same leading rows;
`dbContext.ChangeTracker.Clear()` (line 43) does not change which rows match.

Fix: keyset-paginate on `p.BizId > lastBizId` (or `p.Id` ordering with a `>` cursor) so a batch is
consumed at most once per run; additionally skip-and-log policies whose `InstallmentCount` exceeds the
actual row count.

Confidence: high on the code shape, medium on there existing ≥500 such rows.

---

## P2

### INF-04 | P2 | Jobs / cost control | src/Aqsat.Infrastructure/Jobs/SmsReminderJob.cs:98-106, 136-140 | The "already sent" de-dupe set is bounded to a 14-day window, so any configured offset greater than 14 re-fires the same reminder about every 14 days — the exact cost leak rule 25 is about.

Defect: `var oldestRelevantUtc = ... today.AddDays(-14) ...` truncates `alreadySent`; the catch-up branch
then sees the passed offset as "never sent" and re-sends it. The comment's premise ("any log for a
current offset is at most a day or two old") only holds for offsets ≤ 14.

Failure mode: `OrgSettings.ReminderDaysBefore = "30,7,3,0"` → day 30 sends offset 30; on day 15 the
14-day window has dropped that log, so offset 30 is sent again; a third time around day 1 if the window
slips again. Every extra SMS is 115 toman (`ApiIrClient.cs:24`) times ~960 installments/month for a
blind duplicate — precisely the 185,000/agency/month the rule is protecting. The customer also receives
duplicate nudges that look like a system bug.

Evidence: the write side stamps `OffsetDays = offset` with `SentAt = UtcNow` (lines 178-189), so
correct de-dupe only needs `(InstallmentId, OffsetDays)` — the recency floor is a (documented)
performance optimisation that changes semantics only for offsets > 14 days.

Fix: derive the floor from the data: `today.AddDays(-(maxOffset + 2))` (or query by
`r.OffsetDays == daysUntilDue` instead of loading the whole set), keeping the parameter-count cap the
comment is worried about.

Confidence: high.

### INF-05 | P2 | Jobs / SMS | src/Aqsat.Infrastructure/Jobs/SmsReminderJob.cs:100-106 | Rows logged with `Status = Failed` suppress the reminder forever, so one transient SMS-provider failure permanently skips that reminder for that installment.

Defect: the `alreadySent` query filters on `RecipientType`/`OffsetDays`/`SentAt` but not on
`r.Status == ReminderSendStatus.Sent`; a failed send still writes a `ReminderLog` (lines 178-189,
`Status = sent ? Sent : Failed`), which then counts as "already sent" and neither the exact-offset nor
the catch-up branch will retry it.

Failure mode: api.ir returns 429/500 or the account has no credit at 07:00; `smsSender.SendAsync`
returns false, the log row is written as `Failed`, and the customer is never reminded about that
installment at that offset (the catch-up path is also suppressed because the offset is in
`sentOffsets`). Nobody is alerted beyond the log row.

Evidence: same query used by both branches; the status column exists and is populated
(`ReminderSendStatus.Failed`), so intent is clear.

Fix: add `&& r.Status == ReminderSendStatus.Sent` (and let the catch-up resend; optionally cap retries
per offset).

Confidence: high.

### INF-06 | P2 | EF model (rule 5) | see list | Seventeen FK columns across seven configurations have no index at all — rule 5 ("every FK gets its own index") is violated for real, queried relationships.

Defect: these `HasForeignKey` targets have no `HasIndex` mentioning the FK column in their configuration:

- `src/Aqsat.Infrastructure/Persistence/Configurations/PolicyConfiguration.cs:30-33` — `VehicleId`, `PropertySubjectId`, `ImportBatchId` (only `CustomerId`, `InsuranceLineId`, `MarketerId` are indexed, lines 36-38)
- `src/Aqsat.Infrastructure/Persistence/Configurations/PaymentChequeConfiguration.cs:17` — `CashBoxId`
- `src/Aqsat.Infrastructure/Persistence/Configurations/ExpenseConfiguration.cs:16-17` — `CashBoxId`, `BankAccountId`
- `src/Aqsat.Infrastructure/Persistence/Configurations/ManualReviewConfiguration.cs:13-26` — `CustomerId`, `AssessmentId`, `AssignedToUserId`
- `src/Aqsat.Infrastructure/Persistence/Configurations/RiskWarningConfiguration.cs:13-21` — `CustomerId`, `AssessmentId`
- `src/Aqsat.Infrastructure/Persistence/Configurations/RenewalWatchConfiguration.cs:17-20` — `CustomerId`, `InsuranceLineId`, `MarketerId`, `PolicyId`
- `src/Aqsat.Infrastructure/Persistence/Configurations/InsurerRemittanceConfiguration.cs:16-17` — `CashBoxId`, `BankAccountId`

Failure mode: every `Restrict`-guarded FK lookup (SQL Server must scan the child table on any
parent delete/update attempt), and every "children of this parent" query — e.g. cash-flow/remittance
reports joining `Expenses`/`InsurerRemittances` by `CashBoxId`, "policies for this vehicle"
(`VehiclePlateBackfillJob`, risk plate sync), renewal-watch lookups by customer/policy. On a
960-installments/month agency the `RenewalWatches`/`RiskWarnings` scans are tolerable today and become
table scans as they grow.

Evidence: `HasForeignKey` list per file cross-checked against the file's `HasIndex` list; none of the
listed columns appears in an index. Nothing in the migrations adds them either (they are generated from
this model).

Fix: add `(AgencyId, <Fk>)` indexes (AgencyId first, per rule 3) for each listed FK, in one migration.

Confidence: high.

### INF-07 | P2 | EF model (rule 3) | see list | Three indexes do not lead with `AgencyId`, the exact shape rule 3 forbids.

- `src/Aqsat.Infrastructure/Persistence/Configurations/PaymentChequeConfiguration.cs:20` — `builder.HasIndex(c => c.PaymentId).IsUnique();`
- `src/Aqsat.Infrastructure/Persistence/Configurations/InsurerRemittanceLineConfiguration.cs:24` — `builder.HasIndex(l => l.InstallmentId).IsUnique().HasFilter(...)`
- `src/Aqsat.Infrastructure/Persistence/Configurations/MarketerConfiguration.cs:25` — `builder.HasIndex(m => m.AppUserId).IsUnique().HasFilter(...)`

Failure mode: under RLS every query is `AgencyId`-prefixed, so these indexes cannot serve the tenant
predicate and each lookup becomes a scan of the whole index — e.g. the receipts list joining
`PaymentCheques` by payment, the remittance builder's "is this installment already remitted" check
(runs per installment line), and the marketer-profile lookup on login. It also means the uniqueness
enforcement is global rather than per tenant, which is correct for `AppUserId` but should be written as
`(AgencyId, AppUserId)` for index usability only if the business invariant allows it — for
`PaymentCheques.PaymentId` and `InsurerRemittanceLines.InstallmentId` the unique key is genuinely global
because `PaymentId`/`InstallmentId` are globally unique GUIDs, so the fix is a `(AgencyId, …)` *covering*
index added beside the unique one.

Evidence: index definitions quoted above; `AqsatEntityConfiguration`'s auto-index only adds a bare
`(AgencyId)` index, which does not cover these equality lookups.

Fix: add `HasIndex(c => new { c.AgencyId, c.PaymentId })`, `HasIndex(l => new { l.AgencyId, l.InstallmentId })`,
`HasIndex(m => new { m.AgencyId, m.AppUserId })` alongside the existing unique indexes (or re-order the
unique index and accept the global-key semantics via a separate unique constraint).

Confidence: high.

### INF-08 | P2 | Concurrency (rules 1, 7, 9) | src/Aqsat.Infrastructure/Persistence/Configurations/RecordLockConfiguration.cs:11 + src/Aqsat.Infrastructure/Concurrency/RecordLockService.cs:23 | `RecordLocks` is the only table whose primary key stays clustered on a random GUID, has no `BizId`, no `RowVersion` and no soft-delete columns — the exact rule-1 anti-pattern, on a hot insert path.

Defect: `builder.HasKey(l => l.Id);` with no `.IsClustered(false)` and no `BizId` identity clustered index
(compare `AqsatEntityConfiguration.cs:17-26`), while the service inserts `var newId = Guid.NewGuid();`.

Failure mode: every record acquire/renew that has to INSERT (first lock on a record, and every acquire
after the previous lock row was swept) is a clustered-index insert at a random point of the
`RecordLocks` heap-ordered B-tree, with page splits; under many concurrent editors this is exactly the
insert-perf death the rule describes. Also `RecordLock`/`RecordPresence` (`src/Aqsat.Domain/RecordLock.cs`,
`RecordPresence.cs`) have no `IsDeleted/DeletedAt/RowVersion`, so they cannot satisfy rule 9 at all.
`docs/CONCURRENCY.md:102-113` shows the same (old) model, so this is a documented deviation that was
never reconciled with rules 1/7/9.

Evidence: only four `HasKey` sites exist outside `AqsatEntityConfiguration` (`AuditEntryConfiguration` =
bigint identity, `RecordPresenceConfiguration` = identity, `OrgSettings`/`RiskSettings`/`AgencyCreditBalance`
= natural keys); `RecordLockConfiguration` is the sole GUID-clustered one.

Fix: give `RecordLock` a `long BizId` identity clustered index (and `Id` non-clustered), or at minimum
`HasKey(l => l.Id).IsClustered(false)` plus a clustered `BizId`; add `RowVersion` if any code updates
these rows through EF (the MERGE path bypasses it anyway).

Confidence: high.

### INF-09 | P2 | Rule 7 (no hard deletes) | see list | Four code paths physically delete rows, three of them from tables that are `SoftDeletableEntity` and therefore bypass the global soft-delete query filter.

- `src/Aqsat.Infrastructure/Concurrency/PresenceService.cs:86` — `dbContext.RecordPresences.RemoveRange(rows)` (physical delete on disconnect)
- `src/Aqsat.Infrastructure/Concurrency/PresenceService.cs:94` — `ExecuteDeleteAsync` in `SweepExpiredAsync`
- `src/Aqsat.Infrastructure/Jobs/PresenceAndLockSweepJob.cs:33-35` — `ExecuteDeleteAsync` on `RecordLocks`
- `src/Aqsat.Infrastructure/Monitoring/MetricsSamplerJob.cs:234-242` — `IgnoreQueryFilters().ExecuteDeleteAsync()` on `MetricSamples`, `EndpointStats`, `SecurityEvents`, `AlertOccurrences` (all `SoftDeletableEntity`, and `SecurityEvents` is the security audit feed)

Failure mode: rule 7 is stated as non-negotiable ("No hard deletes. `IsDeleted` + `DeletedAt`"). For the
telemetry tables the practical consequence is that the `IsDeleted`/`DeletedAt`/`RowVersion` columns and
the global filter on `SecurityEvents`/`AlertOccurrences` are dead weight, and a security incident's rows
(sign-in attacks, permission denials) vanish irrecoverably at day 90 — no soft-delete trail, no
"who deleted it". For `RecordPresence`/`RecordLocks` `docs/CONCURRENCY.md:148-152` does sanction periodic
cleanup, so those two are a documentation conflict the team must resolve explicitly.

Evidence: `MetricSample`/`EndpointStat`/`SecurityEvent`/`AlertOccurrence` all derive `SoftDeletableEntity`
(`src/Aqsat.Domain/Monitoring/*.cs`); `IgnoreQueryFilters()` is even used deliberately, proving the
soft-delete machinery exists and is being bypassed.

Fix: either mark these tables as explicitly exempt in CLAUDE.md-equivalent docs (and drop the misleading
soft-delete columns), or convert the pruning to `ExecuteUpdate(s => s.SetProperty(e => e.IsDeleted, true)
.SetProperty(e => e.DeletedAt, now))`.

Confidence: high (violation), medium on which way the owner wants it resolved.

### INF-10 | P2 | Error handling (rule 15) | see list | Three "duplicate = success" handlers treat *any* `DbUpdateException` as an idempotency win and detach all pending changes, silently discarding legitimate writes.

- `src/Aqsat.Infrastructure/Jobs/SmsReminderJob.cs:201-206` — `catch (DbUpdateException) { dbContext.ChangeTracker.Clear(); }`
- `src/Aqsat.Infrastructure/Jobs/RenewalWatchJob.cs:167-175` — detaches every non-`Unchanged` entry
- `src/Aqsat.Infrastructure/Jobs/AgencyStatsRollupJob.cs:113-122` — same

Failure mode: a rowversion concurrency conflict, a `Restrict` FK violation, an RLS BLOCK-predicate
rejection (error 33504, which the codebase documents elsewhere), a NOT NULL violation or a deadlock
would all be interpreted as "another run already inserted the duplicate". In `RenewalWatchJob` this
discards every newly created `RenewalWatch` for the agency *and* the reminder logs of SMSes that were
already sent and paid for — the exact failure the SmsReminderJob comment (lines 191-196) says was
fixed there. Nobody is told; only a successful path is ever logged.

Evidence: `MetricsSamplerJob.cs:245-247` and `InstallmentPaymentLinkService.cs:318-333` show the
stricter pattern already used in this codebase (inspect the inner exception, re-query to confirm).
These three do not.

Fix: extract the `IsDuplicateKey(ex)` predicate (2601/2627) used by `MetricsSamplerJob` into a shared
helper and rethrow anything else; log a warning on the swallowed path.

Confidence: high.

### INF-11 | P2 | ApiIr / reporting | src/Aqsat.Infrastructure/ApiIr/ApiIrClient.cs:227-235 with src/Aqsat.Infrastructure/Stats/AgencyStatsService.cs:79-90, 142-171 | `WasSandboxed` is written on every call row and never read anywhere, so sandbox calls (which cost nothing) are priced at full rate into the agency's cost reporting.

Defect: `CallAsync` records `CostToman = costToman` and `WasSandboxed = wasSandboxed` unconditionally;
`AgencyStatsService` sums `CostToman` for `SendSms`/`SmsOTP` and the inquiry services with no filter on
`WasSandboxed`.

Failure mode: with the default `ApiIr:AllowPaidEndpoints = false` (sandbox), every SMS/inquiry is routed
to `/api/Sandbox/Echo` and costs the operator 0 rial, yet the owner's پروندهٔ نمایندگی panel shows
"SMS cost" and "inquiry cost" at 115 / 5,700 / 6,100 toman per (simulated) call — a fabricated spend
line on the dashboard that drives the SMS cost-control decisions rule 25 is built around. Conversely,
the column that exists to distinguish the two cases has zero readers: grep `WasSandboxed` → domain
property, one writer (`ApiIrClient.cs:233`), and migrations/designer snapshots only.

Evidence: grep across the repo (src + tests); no query, projection, report, or DTO touches it.

Fix: in `AgencyStatsService`, filter `!l.WasSandboxed` for cost (and decide whether the count should
still include sandboxed rows, with the UI labelling it), or store `CostToman = 0` for sandboxed calls.

Confidence: high on the dead column; medium on whether pricing sandbox rows was deliberate (the comment
at `ApiIrClient.cs:34-38` claims it is, which is itself the defect).

### INF-12 | P2 | Customers / data integrity | src/Aqsat.Infrastructure/Customers/CustomerCreationService.cs:115-121 with src/Aqsat.Infrastructure/Persistence/Configurations/CustomerConfiguration.cs:51-57 | The national-ID duplicate check is a read-then-insert with no unique index behind it, so the race it claims to handle produces two customer rows.

Defect: `var duplicate = await dbContext.Customers.AsNoTracking().AnyAsync(c => c.NationalId == normalizedNationalId, ct);`
then insert. The only indexes on the natural key are non-unique:
`HasIndex(c => new { c.AgencyId, c.NationalId })` and `HasIndex(c => new { c.AgencyId, c.NationalIdHash })`
(lines 52, 57).

Failure mode: two tabs / a double-submitted wizard / a retried POST → two `Customers` with the same
national ID in the same agency. Installments, payments and commission slices then attach to different
rows for the same person; the countdown and collection worklists double-count; the marketer's "my
customers" list shows the person twice. The comment at lines 111-114 explicitly claims the check covers
"any race between two tabs", which it cannot without a database constraint (compare
`MarketerConfiguration.cs:25`, where the one-marketer-one-agency invariant *is* a filtered unique index,
per the CLAUDE.md requirement for exactly that pattern).

Evidence: no `IsUnique()` on any `NationalId`/`NationalIdHash` index; the check is on a tracked-context
separate query with no transaction/isolation.

Fix: add `HasIndex(c => new { c.AgencyId, c.NationalId }).IsUnique().HasFilter("[IsDeleted] = 0 AND [NationalId] IS NOT NULL")`
(and catch the 2601/2627 as the existing Persian "already registered" message). Verify existing data
for duplicates before creating the index.

Confidence: high on the missing constraint; medium on how often the race fires.

### INF-13 | P2 | Monitoring / alerting | src/Aqsat.Infrastructure/Monitoring/AlertEvaluationService.cs:50-52 | `ToDictionaryAsync(o => o.RuleId)` throws `ArgumentException` if a second non-resolved occurrence exists for one rule, aborting the whole minute's alert evaluation.

Defect: `var openOccurrences = await dbContext.AlertOccurrences.Where(o => o.Status != AlertStatus.Resolved).ToDictionaryAsync(o => o.RuleId, ct);`
— `AlertOccurrenceConfiguration` (`MonitoringConfigurations.cs:67-75`) indexes `Status` and `StartedAt`
but has no uniqueness on `RuleId`, and the "already firing → extend" branch (lines 97-105) is a
read-then-insert with no locking.

Failure mode: two sampler passes overlap (a delayed run plus the next minute's, or a manual
`Requeue`), both see no open occurrence for rule X, both INSERT → next run throws on the duplicate key,
`MetricsSamplerJob`'s catch-all logs "اجرای نمونه‌بردار متریک ناموفق بود" and alert evaluation, brute-force
detection *and* pruning are skipped for that minute; the throwing state persists until someone resolves
one of the duplicates manually.

Evidence: no unique index on `AlertOccurrences.RuleId`; the `openOccurrences` dictionary is the only
guard; `AlertEvaluationServiceTests`/`AlertEvaluatorTests` cover only the pure evaluator.

Fix: `HasIndex(o => o.RuleId).IsUnique().HasFilter("[Status] <> 2")`-style filtered unique index (or
group in code: `.GroupBy(o => o.RuleId).ToDictionary(g => g.Key, g => g.First())` plus resolution of the
extras), and treat a duplicate-key as success.

Confidence: medium-high.

### INF-14 | P2 | Monitoring / unbounded growth | src/Aqsat.Infrastructure/Monitoring/RequestMetricsMiddleware.cs:35-40 + src/Aqsat.Infrastructure/Monitoring/RequestMetricsAggregator.cs:53 + src/Aqsat.Infrastructure/Jobs/MetricsSamplerJob.cs:74-85, 236-237 | Unrouted requests are keyed by their raw URL path, and each distinct one becomes a persisted `EndpointStat` row retained for 8 days.

Defect: `RouteTemplate` falls back to `context.Request.Path.Value` when no route matched; the aggregator
accepts up to 200 distinct paths per minute bucket; the sampler persists one `EndpointStat` row per
path per minute; pruning only removes rows older than 8 days.

Failure mode: a scanner fuzzing `/wp-admin`, `/.env`, `/phpmyadmin...` generates 200 new paths/minute →
288,000 rows/day → ~2.3 M rows over the retention window, all inserted through the same
`SaveChangesAsync` batch the sampler needs for `MetricSample` and the health/alert pass. The owner's
APM panel is also flooded with junk endpoints. No authentication needed.

Evidence: `bucket.Paths.Count < 200` is the only cap (per bucket, not per day); the fallback is explicit;
`PruneAsync` retention is 8 days.

Fix: only record a path when a route template exists (drop 404s, or bucket them as `"(unmatched)"`);
additionally cap `Paths` and skip persisting paths with count 1.

Confidence: high on the mechanism, medium on real-world exposure.

---

## P3

### INF-15 | P3 | Monitoring / unbounded growth | src/Aqsat.Infrastructure/Monitoring/RequestMetricsAggregator.cs:186-205 | `EfCommandDurationStats` is a process-lifetime `ConcurrentDictionary` keyed by the first 200 chars of every distinct SQL text, with no eviction or cap.

Failure mode: any query whose text varies per execution (dynamic sort/filter composition, `IN`-list
expansion, raw `ExecuteSqlInterpolated` texts, Hangfire storage SQL) permanently adds an entry per
shape; the "slow queries" panel's `TopSlow` then sorts the ever-growing dictionary on every request to
`/api/monitoring`. Slow, silent memory creep in the API process.
Evidence: `Record` has no size check; `TopSlow` (line 197) orders the whole set; read at
`MonitoringController.cs:151`.
Fix: keep a cap (e.g. 500 entries) and evict the lowest-count/highest-age, or key on a normalised
command prefix + hash.
Confidence: medium-high.

### INF-16 | P3 | RLS scope hygiene | see list | Seven jobs set the ambient agency with a bare `AgencyContext.Current = agencyId` instead of `AgencyContext.BeginScope(...)`, so the scope is never restored.

Sites: `Jobs/DeadlineRecalculationJob.cs:31`, `Jobs/PresenceAndLockSweepJob.cs:29`,
`Jobs/RenewalWatchJob.cs:31`, `Jobs/RiskAssessmentJob.cs:33`, `Jobs/PolicyNumberBackfillJob.cs:31`,
`Jobs/NationalIdHashBackfillJob.cs:30`, `Jobs/NationalIdPlaintextBackfillJob.cs:57`,
`Jobs/VehiclePlateBackfillJob.cs:30`, `Concurrency/PresenceService.cs:19,77`.

Failure mode: `AgencyContext`'s own doc comment (`Persistence/AgencyContext.cs:38-46`) states a bare
assignment leaks to whatever runs after the block in the same async flow, and `SmsReminderJob.cs:45` and
`AgencyStatsService.cs:335-355` do it correctly. Here the last agency processed remains ambient after
`RunAsync` returns — any code appended to these jobs later (a summary audit row, a notification, a
`SaveChanges` in a `finally`) silently writes/reads under that agency's RLS scope, which reads as
"zero rows" or, worse, lands a row in the wrong tenant.
Evidence: grep `AgencyContext.Current\s*=` (22 hits) vs. `BeginScope` (2 sites).
Fix: wrap each loop body in `using var scope = AgencyContext.BeginScope(agencyId);`.
Confidence: high on the pattern, medium on current impact (no post-loop DB work today).

### INF-17 | P3 | Audit (rule 28) | see list | 15 audit writes use `PolicyId = Guid.Empty`, so per-policy history (`IX_Audit_Policy` on `(AgencyId, PolicyId, OccurredAt)`) can never surface them.

Sites: `Portal/InstallmentPaymentLinkService.cs:417` (payment-link revoked), `Portal/PortalInvitationService.cs:153, 363`,
`Risk/RiskAssessmentService.cs:247, 349`, `Risk/RiskReviewService.cs:47, 88, 114`,
`Risk/NetworkRiskQueryService.cs:138`, plus Api-side `SignupController.cs:170`,
`CustomersController.cs:468`, `AgencySettingsController.cs:188, 400`, `RiskSettingsController.cs:138`.

Failure mode: rule 28 says "Some audit row carries `PolicyId`", but customer-level, settings-level and
risk-level events are unreachable from a policy timeline; where the event does relate to a policy (e.g.
payment-link revocation for a customer with one policy), the timeline simply shows a gap.
Evidence: rule 28 text; `InsurerRemittance.cs` documents `Guid.Empty` as the accepted sentinel, so this
is a known pattern being extended to events that *do* have a policy.
Fix: populate the policy id where one exists (link → the installment/policy the operator was viewing),
and require an explicit `null`-semantics decision for genuinely policy-less rows.
Confidence: high on the sites, medium on which are acceptable.

### INF-18 | P3 | Dead code / duplication | see list | Four sets of near-identical implementations that have already drifted, so a fix in one will miss the others.

- Three OTP services with the same 6-digit/5-minute/single-use logic: `Platform/PlatformOtpService.cs`, `Platform/AgencyOtpService.cs`, `Platform/SignupOtpService.cs` (only the cache-key prefix and the agency id differ).
- `RecomputeStatus(decimal paidAmount, decimal amount)` duplicated verbatim 3×: `Payments/PaymentReversalService.cs:137`, `Portal/InstallmentPaymentLinkService.cs:487`, `Api/Controllers/PaymentsController.cs:363`.
- "Run work inside an agency scope with `OpenConnectionAsync` + restore" duplicated 4×: `Portal/PortalInvitationService.cs:415-462` (two variants), `Portal/PolicyVerificationService.cs:1005-1027`, `Stats/AgencyStatsService.cs:335-355`, plus `Portal/InstallmentPaymentLinkService.cs:454-485`.
- `Truncate(string?, int)` duplicated 3× with identical bodies: `Payments/GatewayPaymentCoordinator.cs:345`, `Payments/ZarinPalPaymentGateway.cs:331`, `Payments/GooyaPayPaymentGateway.cs:235`.

Deletion/replacement is safe (no reflection, config or Hangfire job name references these helpers); the
scope helpers and `RecomputeStatus` should be extracted to one internal helper each, the OTP trio to one
generic `OtpService(cacheKeyPrefix)`.
Confidence: high.

### INF-19 | P3 | Dead code (parked) | src/Aqsat.Infrastructure/ApiIr/ApiIrClient.cs:46-70, 32 | `IApiIrClient.IsHolidayAsync` and `IsHolidayCost` have zero production call sites.

Evidence: grep `IsHolidayAsync` → interface declaration (`Application/ApiIr/IApiIrClient.cs:42`), the
single implementation, two test doubles, and `ApiIrClientTests.cs:110-115`. Registered
`IHolidayChecker` is `Schedule/WeekendOnlyHolidayChecker.cs` (`DependencyInjection.cs:100`), which never
touches api.ir. The comment at lines 46-49 and `IApiIrClient.cs:27-31` state this is a deliberate park.

Deletion is *not* recommended — it is the documented "flip a line to re-enable the paid lookup" path.
Keep as-is; the only action is to make sure nobody "cleans it up" as dead code.
Confidence: high.

### INF-20 | P3 | Monitoring / fragile idempotency | src/Aqsat.Infrastructure/Jobs/MetricsSamplerJob.cs:245-247 | `IsDuplicateKey` classifies duplicates by matching English substrings in `ex.InnerException.Message`.

Failure mode: a SQL Server instance with a non-English default language, or a future provider/EF version
changing the message, makes the check return false for a genuine duplicate; the `DbUpdateException` then
escapes `SaveChangesAsync` into the outer catch (`RunAsync` lines 111-114), so the whole minute's sample —
including `HealthStatus`, `DbProbeMs` and disk — is lost, `DetectBruteForceAsync`/`EvaluateAsync`/`PruneAsync`
are all skipped, and every retry fails the same way while the metric row stays missing.
Evidence: the predicate is `Message.Contains("duplicate key" | "unique index", OrdinalIgnoreCase)`.
Fix: check `SqlException.Number is 2601 or 2627` instead of the message text; use the same helper for
INF-10's sites.
Confidence: high.

### INF-21 | P3 | Test coverage gaps (untested logic in scope) | tests/Aqsat.UnitTests | Six pieces of Infrastructure logic with real failure modes have no test at all.

- `Jobs/DeadlineRecalculationJob.cs` — no test anywhere (the whole "holidays shift the deadline" recomputation is unverified).
- `Jobs/AgencyStatsRollupJob.cs` / `Stats/AgencyStatsService.cs` — no test; this is where INF-11's sandbox cost bug lives.
- `Jobs/PresenceAndLockSweepJob.cs` — no test (the `ExecuteDeleteAsync` in INF-09).
- `Monitoring/MetricsSamplerJob.cs` — no test (INF-13/14/20 all live here; `Monitoring/*Tests` cover only the evaluator, endpoints and log reader).
- `Jobs/AgencyCommissionBackfillJob.cs` — no test (INF-03).
- `SmsReminderJob` catch-up/missed-offset branch — `SmsReminderJobTests.cs` covers only the exact 7→3 windows; INF-01/04/05 are all in the uncovered branches.
- `Payments/GatewayPaymentCoordinator.ChargeAsync/VerifyAsync` — `GatewayContractTests.cs` exercises the PSP adapters and the safety guard, but not the coordinator's supersede/expiry/idempotent-verify logic.
Fix: at minimum unit-test the three SMS offset branches, the sampler's duplicate-minute path, and the rollup's sandbox-cost filter.
Confidence: high (file-level absence verified against the test tree).

---

## Checked and found clean

- **`DeleteBehavior.Restrict` globally** — `Persistence/AppDbContext.cs:288-293` loops every FK; `MigrationSafetyTests` asserts no migration contains `ReferentialAction.Cascade`. No cascade found.
- **Soft-delete query filters** — one global filter generated for every `SoftDeletableEntity` subtype (`AppDbContext.cs:276-286`); no per-entity `HasQueryFilter` overrides that would drop it.
- **GUID PK non-clustered + `BizId` identity clustered** — `AqsatEntityConfiguration.cs:17-26` covers every `Entity` subtype (only `RecordLock` deviates → INF-08).
- **Money precision** — every decimal money/rate property I audited carries `HasPrecision(18,0)` (amounts) or `(9,4)`/`(5,2)` (rates/percentages): Policy, Installment, Payment, PaymentAllocation, PaymentCheque, Collateral, CashBox, BankAccount, Expense, FundTransfer, CommissionPayout, InsurerRemittance(+Line), Endorsement, GatewayTransaction, AgencyStatsDaily, ApiIrCallLog, PropertySubject, AgencyCommissionRate, MarketerRate, OrgSettings.MonthlyCollectionGoal.
- **Payment idempotency unique index** — `PaymentConfiguration.cs:30-32` is `(AgencyId, InstallmentIdHint, PaidOn, Amount)` filtered `[IsDeleted] = 0`; `InstallmentIdHint` is a non-nullable `Guid` (`Domain/Payment.cs:20`), so the NULL-duplicate hazard of a nullable dedupe column does not apply. Duplicate-key-as-success is implemented on the portal path (`InstallmentPaymentLinkService.cs:314-334`).
- **Marketer one-agency** — `MarketerConfiguration.cs:25` filtered unique index on `AppUserId`.
- **Audit override correctness** — `AppDbContext.SaveChangesAsync:144-227` writes audit rows in the same transaction (nested-safe when the caller owns one), snapshots the property diff before the first save, composes the Persian description at write time, redacts `[AuditSensitive]` properties (`Customer.NationalId`, `Marketer.NationalId`) to `"changed"`, always populates `PolicyId` from `IAuditableEntity`, and rethrows on any failure. `AuditInfrastructureTests` proves atomicity including a forced failure in the audit phase.
- **RLS mechanism** — `AgencySessionContextInterceptor` re-stamps on every open and on every command when the ambient scope changes, forgets the cached stamp on rollback, and sends only `'1'`/NULL for the hierarchy flag. `fn_AgencyAccessPredicate`/`fn_AgencyReadPredicate` fail closed on a NULL session context (no rows, not all rows). Hierarchy widening is opt-in per request, requires the `X-Organization-Scope: tree` header *and* an HQ/Regional membership (`Auth/ScopeResolutionMiddleware.cs:104-117`), and BLOCK predicates stay strict-equality so a widened session cannot write into a subordinate agency (`Migrations/20260928110000_AddAgencyHierarchyReadScope.cs:14-29, 127-148`).
- **Empty/invalid scope → throw** — `ScopeResolutionMiddleware` returns 403 for: no `sub`, no memberships, unknown `X-Organization-Id`, inactive organization, inactive user. `ScopeGuard.EnsureExistsInScopeAsync` throws instead of returning empty.
- **api.ir `success` flag** — `ApiIrClient.ParseEnvelopeAsync` reads `success` first, falls back to the numeric `code` only when the flag is absent, and never reads `data` when `success` is false (`ApiIrClient.cs:273-307`); `ChequeColor`/`UnpaidCheque`/`ActiveLoans` all go through it.
- **api.ir sandbox routing** — `CallAsync` routes every call marked `isPaidEndpoint` to `/api/Sandbox/Echo` unless `AllowPaidEndpoints` is on; `AllowPaidEndpoints` defaults to `false` in `ApiIrOptions`. API key resolution is server-side only; the `Bearer ` prefix is normalised; panel settings are cached 15 s.
- **Credit-check 30-day cache (rule 26)** — implemented at the data layer: `PolicyVerificationService.cs:144-156` reuses any `CreditReport` with `RawSuccess` inside `ReportReuseWindow` and copies it to the new policy without a new inquiry. IsHoliday caches to the queried date's midnight; ChequeColor caches 30 days.
- **Mock gateway refusal in Production** — `PaymentGatewaySafetyGuard.RefuseReason` is called at the single choke point `GatewayPaymentCoordinator.ChargeAsync:194-197` before any gateway call; covered by `GatewayContractTests.cs:359-396`; the deployed environments do set `ASPNETCORE_ENVIRONMENT=Production` (`docker-compose.prod.yml:58`, `web.config.stdout:10`).
- **Gateway amount unit/range** — `PspAmount.TryToWholeToman` rejects zero/negative/fractional amounts; both PSPs send `long`, ZarinPal pins `currency = "IRT"` on request *and* verify; `MinAmountToman`/`MaxAmountToman` are enforced in the coordinator and again in each adapter.
- **Callback token handling** — a callback cannot name its own provider (`ResolveCallbackTransactionAsync` tries each registered reader and requires `transaction.Provider == gateway.Provider`), and both `Finalize*CallbackAsync` paths only settle after a server-to-server `VerifyAsync`, never on the callback's success flag alone.
- **Concurrency: locks are not taken on reads** — `RecordLockService` is only reachable through `ILockService` from write endpoints; no read path in Infrastructure acquires or renews a lock.
- **ScopeGuard / rule 11 usage** — `IScopeGuard` is used where a *cross-entity id* is accepted from the client (customer id in the portal/payment-link controllers, `PortalInvitationService.cs:64`); other controllers resolve by loading the row (RLS-hidden ⇒ null ⇒ throw), which satisfies the rule without the extra query.

## Needs Lead verification by building/tests

1. INF-01/04/05 (SMS offsets) — write the three unit tests; no build is possible in this sandbox.
2. INF-02 — the concurrent-payment-during-redirect window needs a two-context integration test to confirm `applied == 0` behaviour end to end.
3. INF-03 — needs a fixture with ≥500 `InstallmentCount > 0` policies that have no installment rows to prove the non-termination.
4. INF-06/07/08 — index changes require a new migration; review the generated `CreateIndex` statements and confirm no migration hand-creates these indexes already (I checked `20260928110000` for `Organizations.ParentId` only).
5. INF-11 — confirm with the owner whether sandbox calls are meant to be priced in the panel; if yes, the UI must label them.
6. INF-12 — run a duplicate-national-ID scan before adding the unique index (`SELECT AgencyId, NationalId, COUNT(*) ... GROUP BY ... HAVING COUNT(*) > 1`), since existing import data may violate it.
7. INF-13/14/20/21 — a full `dotnet test` run is required; I could not compile or execute anything (sandbox blocks the C# compiler child process), so every "passes today" statement above is read-only inference.
8. `RlsCoverageTests` and `RowLevelSecurityTests` are the authority for the RLS claims; I verified the predicate SQL and the policy table lists by reading the migrations, not by running the suite.

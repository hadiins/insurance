# Business-rule audit — دفتر اقساط (Aqsat)

Scope: CLAUDE.md ("NON-NEGOTIABLE RULES", "Business rules that are easy to get wrong", "Money rules",
"Multi-line from day one", "Marketer access", "Cost control") + docs/PHASE-1-SPEC.md, end to end
(entity → service/controller → UI). Static review only; nothing was compiled, run or modified.
Findings are ordered by severity. IDs are stable for cross-reviewer reference.

---

## BR-01 | P1 | Cancelled (rejected) policies keep live installments in countdown, worklist, SMS and payment allocation
- **Rule violated:** «A slice becomes payable only on **FULL settlement** of its installment. Partial is not enough… Partial default ⇒ proportional: settled installments pay, unsettled ones never activate.» (CLAUDE.md, Money rules). The system's own reports already encode the missing invariant: a cancelled policy may carry no commission expense (`ReportsController.cs:204`, `ReportsController.cs:223`, `AgingReportController.cs:34`).
- **file:line:** `src/Aqsat.Infrastructure/Portal/PolicyVerificationService.cs:549-552` (rejection sets `policy.Status = Cancelled` and nothing else); consumers that never filter it: `src/Aqsat.Infrastructure/Jobs/SmsReminderJob.cs:73-76`, `src/Aqsat.Api/Controllers/CountdownController.cs:32-36`, `src/Aqsat.Api/Controllers/InstallmentsController.cs:268-269`, `src/Aqsat.Api/Controllers/PaymentsController.cs:138-142` + `:216-241`.
- **Defect:** A policy is scheduled (installments + both commission ledgers) at wizard step 3, *before* verification; if the agency rejects it at step 4, only `Policy.Status` changes — its `Installment` rows stay `Unpaid` and its `CommissionEntry`/`AgencyCommissionEntry` rows stay `Pending`, and every quoting consumer keys only off `Installment.Status`.
- **Concrete wrong outcome:** (a) the customer of a rejected policy receives paid dunning SMS; (b) the Today/Countdown headline `OWED`/`SHORTFALL` (the largest number on the screen, §3.3) is inflated by the cancelled policy's full remaining principal; (c) the next payment received from that customer is allocated **oldest-due-first**, i.e. possibly onto the cancelled policy's installment (`PaymentsController.cs:138-166`), which flips that installment's commission to `Payable` (`:225-241`) — the agency then pays a marketer commission on a policy it rejected (e.g. 1,000,000 installment → 50,000 toman at 5%).
- **Evidence:** rejection path `PolicyVerificationService.AgencyDecisionAsync` (`if (!approve) policy.Status = PolicyStatus.Cancelled;`) writes no installment/commission cleanup; `CountdownController.Get` sums `i.Status != Settled` rows only; `PaymentsController.RecordPaymentAsync`'s "unsettled" set is `i.Policy.CustomerId == customerId && i.Status != Settled`.
- **Suggested fix:** on rejection, soft-cancel the policy's open installments (or add `&& i.Policy.Status != PolicyStatus.Cancelled` to each of the four queries); add a test that a rejected policy contributes 0 to countdown OWED and can never receive an allocation.
- **Confidence:** high

## BR-02 | P1 | Editing an installment amount down to the paid amount settles it but never activates the commission slice — marketer silently underpaid forever
- **Rule violated:** «A slice becomes payable only on FULL settlement of its installment.» / «The down payment gets its own commission slice, payable immediately. Forgetting this silently underpays every marketer.» (CLAUDE.md, Money rules); PHASE-1-SPEC §2.7: «Every edit: audit row + `IsManuallyEdited` + commission recalculation for that installment».
- **file:line:** `src/Aqsat.Api/Controllers/InstallmentsController.cs:194-210` (status recomputed to `Settled`) vs `:247-256` (only `Amount`/`BasePortion` recalculated — no `CommissionStatus`/`EligibleAt` touch anywhere in the file).
- **Defect:** `newAmount == PaidAmount` is explicitly allowed (`:201-204` rejects only `newAmount < PaidAmount`), and `:207-209` then sets `Status = Settled`; the only code that flips an *installment* slice to `Payable` lives in `PaymentsController.cs:225-241` and `PaymentReversalService.cs:42-59`, so the edit path settles the installment without activating its slice.
- **Concrete wrong outcome:** the sanctioned way to close a customer who pays less than was scheduled (no discounts allowed, so the agent writes the amount down) leaves the marketer's slice `Pending` permanently. Example: installment 1,000,000 @5% = 50,000 toman slice, customer pays 600,000, agent edits amount to 600,000 → installment `Settled`, slice stays `Pending`; the marketer is never paid that 50,000 and no report flags it.
- **Evidence:** `Update()` full body (`InstallmentsController.cs:175-263`); no recurring job repairs statuses (`Program.cs:449-491` registers only deadline/presence/SMS/renewal/risk/backup/stats/metrics jobs).
- **Suggested fix:** after recomputing status in `Update()`, if it became `Settled`, flip `CommissionEntry`/`AgencyCommissionEntry` to `Payable` with `EligibleAt` (extract the existing block from `PaymentsController` into a shared helper used by both paths).
- **Confidence:** high

## BR-03 | P1 | Installment amount edit breaks the commission guard — Σ slices no longer equals `NetPremium × rate`
- **Rule violated:** «**Guard:** `downShare + Σ instShare == totalCommission` to the rial. Assert it in a test.» and «Slices proportional to *amount*… A slice becomes payable only on FULL settlement» (CLAUDE.md, Money rules; PHASE-1-SPEC §3.5).
- **file:line:** `src/Aqsat.Api/Controllers/InstallmentsController.cs:247-256`; guard implemented in `src/Aqsat.Application/Commission/CommissionGenerator.cs:37-47` and tested in `tests/Aqsat.UnitTests/Commission/CommissionGeneratorTests.cs:9-26`.
- **Defect:** the edit path recomputes one slice as `NetPremium × (newAmount / TotalReceivable) × rate` and leaves every sibling slice (including the last one that carries the rounding remainder) untouched; nothing re-derives or re-balances the ledger.
- **Concrete wrong outcome (exact):** NetPremium = TotalReceivable = 10,700,000, rate 5% → totalCommission = 535,000; down 1,700,000 → downShare 85,000; 9 × 1,000,000 → 50,000 each. Agent raises installment #1 to 2,000,000: new slice = 10,700,000 × (2,000,000/10,700,000) × 5% = 100,000, so Σ slices = 635,000 — the marketer is overpaid **100,000 toman**. Lowering #1 to 500,000 leaves Σ = 510,000 (underpaid 25,000). The policy's installments no longer reconcile with `TotalReceivable − DownPayment` either.
- **Evidence:** `InstallmentsController.cs:253-254` (`BasePortion` then `Amount`); no reconciliation call to `CommissionGenerator` anywhere outside `PoliciesController.GenerateScheduleAsync` and `AgencyCommissionBackfillJob`.
- **Suggested fix:** on amount edit, regenerate all slices for the policy with `CommissionGenerator.Generate(policy.NetPremium, lockedRate, policy.TotalReceivable, policy.DownPayment, allInstallments)` and update in place, preserving `Status`/`EligibleAt`; assert Σ in a unit test that includes an edited installment.
- **Confidence:** high

## BR-04 | P1 | Import silently classifies every installment policy as cash when the agency has no contract→template mapping
- **Rule violated:** «**Only 15.6% of installment policies carry the literal label «اقساطی».** 60.6% are identified by the *counterparty contract name*… use the agency-configured contract→template mapping. Getting this wrong loses 80% of records.» (CLAUDE.md, Business rules) + PHASE-1-SPEC §4.4 «report X new / Y duplicate / Z failed with per-row reasons».
- **file:line:** `src/Aqsat.Infrastructure/Import/ImportService.cs:176` (`templates` loaded, never validated), `:309` (`ContractTemplateMatcher.Match`), `:319` (`IsInstallment = matchedTemplate?.IsInstallment ?? false`).
- **Defect:** the Fanavaran commit path hard-fails when the «ثالث» insurance line is missing (`:184-187`) but performs no equivalent check when the template table is empty, and does not count/report rows whose `ContractName` matched nothing — such rows are persisted as cash policies with no error, no `ImportRow` mismatch row and no warning.
- **Concrete wrong outcome:** a first-run 180-row report (76.1% installment per §4.1) imports "successfully" with ~137 policies stored `IsInstallment = false`, `InstallmentCount = 0`. Those rows are invisible to the pending-schedule worklist (`PoliciesController.cs:916-928` filters `IsInstallment && InstallmentCount == 0`) and therefore never get due dates, countdown windows, remittance deadlines or commission — the exact 80% data loss the rule warns about, reported as «جدید: 180».
- **Evidence:** `RunCommitAsync`/`CreatePolicyAsync` as above; `ContractTemplateMatcher.Match` returns `null` for any unmatched/blank name (`ContractTemplateMatcher.cs:14-24`); `ImportCommitReport` carries only new/duplicate/failed (`ImportService.cs:258`) with no unmatched-contract bucket; the import UI shows only those three (`FanavaranImportPage.tsx:157-163`).
- **Suggested fix:** refuse the commit (or at minimum emit one `ImportRowStatus.Failed`-style summary row per distinct unmatched `ContractName`) when `templates.Count == 0` or when the unmatched share exceeds a configured threshold, and surface it in the batch report.
- **Confidence:** high

## BR-05 | P2 | Down-payment commission slice is created `Pending`, not "payable immediately"; it only activates if a receipt happens to be recorded
- **Rule violated:** «**The down payment gets its own commission slice, payable immediately.** Forgetting this silently underpays every marketer.» (CLAUDE.md, Money rules); PHASE-1-SPEC §2.8 «The down payment gets its own slice, eligible immediately».
- **file:line:** `src/Aqsat.Application/Commission/CommissionGenerator.cs:33` returns `PayableImmediately: true`; every writer discards it: `src/Aqsat.Api/Controllers/PoliciesController.cs:1267-1280` hard-codes `Status = CommissionStatus.Pending`.
- **Defect:** `CommissionSlice.PayableImmediately` has no reader anywhere in the repo (grep: only CommissionGenerator itself), and the only flips are `PoliciesController.cs:1142-1156` (`/receive-down-payment`) and `PolicyVerificationService.cs:966-983` (portal settlement) — both require a `Payment` row to exist.
- **Concrete wrong outcome:** a marketer is never paid the down-payment share for any policy whose down payment was collected off-system (imported/backfilled/legacy policies, or an agent who simply forgot the receipt step): e.g. down 1,700,000 of 10,700,000 @5% = 85,000 toman held `Pending` indefinitely, with no aging view or alert. `AgencyCommissionBackfillJob.cs:64-74` proves the no-receipt state is real — it fabricates `EligibleAt = policy.IssueDate` when no down-payment `Payment` exists.
- **Evidence:** grep `PayableImmediately` → 3 hits, all inside `CommissionGenerator.cs`; flip sites listed above; `RecordReceiptPage.tsx:191-193` shows the operator prompt but nothing backstops a missing receipt.
- **Suggested fix:** honour the flag — write the down slice `Payable` with `EligibleAt = policy.IssueDate` at schedule time (or convert the field to explicit "eligible when received" and delete `PayableImmediately`, plus a daily reconciliation job that flips down slices for policies whose down payment is settled).
- **Confidence:** high

## BR-06 | P2 | The only import screen has no preview at all — detected unit/date never shown; the generic mapped import has no UI
- **Rule violated:** «**Cartable amounts are in RIALS. Policy report amounts are in RIALS.** Store TOMAN internally (divide by 10). **Show the unit in every import preview.**» (CLAUDE.md rule 19) + PHASE-1-SPEC §4.4 «Preview always (detected currency and date format shown)» and §4.3 «Generic mapped import… **This is what makes the product work for non-Fanavaran insurers. Not optional.**»
- **file:line:** `src/aqsat-web/src/features/imports/FanavaranImportPage.tsx:62-77` (commit the raw file), `:132-155` (no preview table, no unit/currency label); backend preview exists but is unreachable from the UI: `src/Aqsat.Api/Controllers/ImportsController.cs:58-93`, generic commit `:113-168`; no nav entry for a generic import (`src/aqsat-web/src/app/navConfig.ts:172-179` — only Fanavaran, templates, history, mismatches).
- **Defect:** `POST /api/imports/preview` (returns per-column `DateFormat`/`CurrencyScale`/sample rows) and `POST /api/imports/commit` (with `ImportCommitMeta.AmountsAreInRials`) have **no caller in the frontend** (grep for `/imports/preview`, `/imports/commit`: zero hits), so the operator never sees the detected unit, never sees 20 sample rows before committing, and cannot use the generic mapped import at all.
- **Concrete wrong outcome:** money-unit mistakes are uninspectable in the only shipped import flow; non-Fanavaran agencies have no import path (spec calls it mandatory); a re-mapped or wrong column (e.g. premium-without-tax, or a toman source) is committed straight to the DB with no preview gate.
- **Evidence:** see above; `FanavaranImportPage` only calls `/imports/fanavaran/fields`, `/imports/column-mapping`, `/imports/fanavaran/commit` (lines 38-39, 53, 70).
- **Suggested fix:** call `POST /api/imports/preview` first and render the sample rows with the returned `CurrencyScale`/`DateFormat` and an explicit «ریال → تومان ÷۱۰» banner before enabling commit; add the generic upload page (mapping UI over `ImportTargetFields.All`, with the `AmountsAreInRials` confirmation checkbox).
- **Confidence:** high

## BR-07 | P2 | A missed day-0 (due-date) reminder can never be catch-up sent — `0` doubles as the "nothing missed" sentinel
- **Rule violated:** «Dozens of countdown windows are open simultaneously… the agency never gets locked out» (CLAUDE.md, "The one thing this product does") + the file's own contract: `SmsReminderJob.cs:121-127` «when today is PAST a configured offset, the smallest already-passed offset that was never sent is sent now, as a single catch-up».
- **file:line:** `src/Aqsat.Infrastructure/Jobs/SmsReminderJob.cs:128-145` (esp. `var missed = offsets.Where(...).DefaultIfEmpty().Min(); if (missed == 0) continue;`).
- **Defect:** `DefaultIfEmpty()` yields `0` for "no candidate", but `0` is also a real configured offset (`ReminderDaysBefore = "7,3,0"`). If the job is down / the send fails on the due date, then on the following days the candidate set is `{0}` → `Min() == 0` → `continue`: the offset-0 reminder is skipped on every subsequent run, forever.
- **Concrete wrong outcome:** the most important reminder (due today) is silently never delivered after one missed run; the same happens to all three offsets if the host is down for the whole 7→0 window (candidates `{7,3,0}` → min 0 → everything dropped). No log row, no alert, no retry — a missed deadline warning, which is precisely the failure the product exists to prevent.
- **Evidence:** code trace above; `RenewalWatchJob.cs:137-142` uses the correct `AnyAsync(...)` idempotency pattern without a sentinel, showing the intended shape.
- **Suggested fix:** use a nullable candidate (`int? missed = offsets.Where(...).Cast<int?>().Min();` then `if (missed is null) continue;`) so `0` is a valid send.
- **Confidence:** high

## BR-08 | P2 | "Every marketer view is audited" — the marketer's commission view (and `/me`) write no audit row
- **Rule violated:** «**Every marketer view is audited**, and the agency owner can see what they looked at.» (CLAUDE.md, Marketer access)
- **file:line:** `src/Aqsat.Api/Controllers/MarketerPanelController.cs:94-121` (`/commissions` — no `AuditEntries.Add`), `:25-35` (`/me` — no audit) vs `:70-90` (`/customers` writes one row per policy).
- **Defect:** only one of the three marketer endpoints records a `Viewed` audit row; the commission ledger (policy numbers + amounts for every policy they introduced) is browsable with no trace.
- **Concrete wrong outcome:** the owner's per-file history (`AuditEntry.PolicyId`) and the "what did my marketer look at" query show nothing when a marketer opened the commission view — the confidential financial view is the one the boundary rule most wants logged.
- **Evidence:** the file's own header comment claims "Every view is audited" (`:18`); grep `AuditAction.Viewed` → only the customers loop.
- **Suggested fix:** write one `Viewed` audit row per surfaced policy (or one aggregate row with the count) inside `/commissions`, and one for `/me` (no PolicyId → `Guid.Empty`, same pattern as `CustomersController.cs:465-471`).
- **Confidence:** high

## BR-09 | P2 | Empty `.catch(() => {})` on money-bearing views: blank/zero is rendered instead of an error
- **Rule violated:** «**Empty `catch` is forbidden. Returning an empty list instead of an error is forbidden**… the user assumes there is no data» (CLAUDE.md rule 15) + rule 16 (three states).
- **file:line:** `src/aqsat-web/src/features/marketers/MarketersPage.tsx:118` and `:207` (marketer commission summary), `src/aqsat-web/src/features/marketers/MarketerPanelPage.tsx:48` (marketer's own commissions), `src/aqsat-web/src/features/reports/InsurerRemittancePage.tsx:84` (per-insurer pending liability), also `:90-91`, `InstallmentsWorklistPage.tsx:121`, `RenewalWatchesPage.tsx:75`.
- **Defect:** the promise rejection is swallowed with no `setError` and no error state, so `commissions` stays `null` and the panel renders its "no data" shape.
- **Concrete wrong outcome:** on a 403/500 the agency owner sees «پورسانت: ۰ / قابل پرداخت: ۰» for a marketer who is actually owed money (and may approve a payment batch based on that zero), and the per-insurer remittance liability renders empty — a wrong money figure presented as a fact, with no retry or error text.
- **Evidence:** the catch bodies listed; contrast with the neighbouring call in the same file that does surface its failure (`InsurerRemittancePage.tsx:83` sets an error), showing the missing error state is per-call sloppiness rather than a deliberate design.
- **Suggested fix:** route every money query through the shared error/loading/empty component (rule 16) and `setError` in the catch; ban `catch(() => {})` in lint (`@typescript-eslint/no-empty-function`/`no-floating-promises`).
- **Confidence:** high

## BR-10 | P2 | Overpayment is reported to the agent as "customer credit" but no credit is persisted or ever applied
- **Rule violated:** «**Overpayment flows to the next installment**, editable by the agent. Shortfall carries forward.» (CLAUDE.md rule 22) + PHASE-1-SPEC §3.4 «Leftover → customer credit, flagged.»
- **file:line:** `src/Aqsat.Application/Payments/PaymentAllocator.cs:8-15` + `src/Aqsat.Api/Controllers/PaymentsController.cs:157-165`, `:300` (only returned in the response); UI claim `src/aqsat-web/src/features/today/RecordPaymentDialog.tsx:229-233` («… مازاد — به‌عنوان اعتبار مشتری باقی ماند»).
- **Defect:** the leftover is only the arithmetic gap `Payment.Amount − Σ PaymentAllocation`; nothing stores a credit balance, nothing applies it when a later installment appears (instalment edit creating a new due amount, a new policy for the same customer, or the next scheduled policy), and nothing flags it for review.
- **Concrete wrong outcome:** a 5,000,000 overpayment on a settled policy shows as "credit" to the operator but is silently orphaned: when the customer's next installment is created, the allocator never sees earlier unallocated money (it only looks at `request.Amount`), so the customer is chased for money the agency already holds — or, worse, the balance is collected twice.
- **Evidence:** grep for a credit entity/table → none (`CustomerCreditLimit` is the risk limit); `PaymentAllocator.Allocate` receives only the new payment amount; `InsurerRemittancesController.cs:47-51` even has to treat "payment with no allocations" as a bare receipt.
- **Suggested fix:** persist the unallocated remainder as an explicit customer credit row (or auto-allocate it at the next schedule/payment) and surface it in the payment dialog and the customer file.
- **Confidence:** medium-high

## BR-11 | P2 | The remittance liability screen answers "when was it collected", never "which remittances are late vs the 3-day rule"
- **Rule violated:** «the agency must collect each installment from the customer and **remit it within 3 days of that installment's due date**. Miss the window and the agency's *entire* issuing system is locked» (CLAUDE.md) + «**The 3-day deadline runs per installment**, not on a fixed monthly date» (Business rules).
- **file:line:** `src/Aqsat.Api/Controllers/InsurerRemittancesController.cs:23-75` (`pending` lists only `Status == Settled` installments, sorted by `LastPaidOn`), `:80-134` (`by-insurer` uses `CollectedOn = lastPaid ?? SettlementDeadline`); `src/Aqsat.Domain/Installment.cs:24-25` (`RemittedAt` is declared but **never written** — grep: domain + migrations only); UI columns `src/aqsat-web/src/features/reports/InsurerRemittancePage.tsx:18,38,173` («قدیمی‌ترین دریافتی»), no deadline/overdue column.
- **Defect:** the only per-installment "was this remitted on time" field is dead, so the remittance screens cannot compare anything to `SettlementDeadline`; an installment whose 3-day window is open/passed but is not yet settled (the case that actually locks the agency) never appears in the pending list at all.
- **Concrete wrong outcome:** an agent opens «پرداخت به بیمه‌گر» on day 3 of a window for an unpaid installment and sees nothing due — no overdue remittance count, no days-left figure, and no way to prove later that remittance happened within the deadline. The lockout risk the product is built around is invisible on the screen built for it.
- **Evidence:** the countdown dashboard (`CountdownController`) covers the collection side only; `RemittedAt` has no writer; `pending` filters `SettlementDeadline` nowhere.
- **Suggested fix:** set `Installment.RemittedAt` when a remittance line is created, add `DaysToDeadline`/`IsOverdue` derived per unsettled installment with an open window to `pending`, and expose both on the screen sorted by `SettlementDeadline`.
- **Confidence:** medium

## BR-12 | P2 | The cartable import (sheet `DebitSrdMoavvaghe`) does not exist — no path ever performs the cartable reconciliation
- **Rule violated:** PHASE-1-SPEC §4.2 «Cartable — Sheet `DebitSrdMoavvaghe`. Only installments already inside the window. Optional weekly reconciliation, never a required daily upload.» + CLAUDE.md rule 19 «**Cartable amounts are in RIALS.**»
- **file:line:** repo-wide: no hit for `DebitSrdMoavvaghe`, `Cartable`, or a cartable `ImportType` (`src/Aqsat.Infrastructure/Import/ImportService.cs:24` defines only `PolicyReport`; `FanavaranImportFields.cs:13` only `FanavaranPolicyReport`); no screen in `navConfig.ts:172-179`.
- **Defect:** the second documented import source is entirely unimplemented; the installments it would reconcile (only those inside the settlement window, per the spec) are therefore never imported, and the rial→toman rule for cartable amounts has no code path to test.
- **Concrete wrong outcome:** an agency that works from the cartable cannot seed/verify its countdown windows from the insurer's own file; there is no reconciliation between the system's deadlines and the insurer's, which is the cheapest early-warning check available.
- **Evidence:** grep results above; `ImportService` supports exactly two adapters (generic + Fanavaran policy report).
- **Suggested fix:** implement a third adapter over the same `RunCommitAsync` core with sheet `DebitSrdMoavvaghe`, fixed ÷10 conversion (per rule 19) and per-row matching to existing installments by policy number + seq.
- **Confidence:** high (feature absence is verifiable; whether it is intentionally deferred is a product decision)

## BR-13 | P3 | Fanavaran policy `EndDate` is computed with Gregorian `AddMonths`, unlike every other date in the system
- **Rule violated:** «Due date = policy start date + N months, same day-of-month… Not "30 days"» (CLAUDE.md) — the codebase's own reasoning for doing this in Jalali (`DueDateCalculator.cs:5-11`: "DateOnly.AddMonths silently shifts dates by a day or two. Against a 3-day settlement window, a one-day error is a third of the whole margin").
- **file:line:** `src/Aqsat.Infrastructure/Import/ImportService.cs:467-468` (`var endDate = startDate.AddMonths(durationMonths);`) vs `src/Aqsat.Application/Schedule/DueDateCalculator.cs:31-49` (`AddPersianMonths`).
- **Defect:** `StartDate` is parsed as Jalali (`:462`) but the duration is added in the Gregorian calendar, so the imported `Policy.EndDate` disagrees with the Jalali month arithmetic used everywhere else.
- **Concrete wrong outcome:** e.g. start 1404/06/31 (2025-09-22) with a 6-month duration → code stores 2026-03-22 = 1405/01/02, while Jalali +6 months clamps to 1404/12/29 (= 2026-03-20), a 2-day error that flows into renewal auto-watches (`RenewalWatchJob.cs:49-51`, `CurrentExpiryDate = policy.EndDate`) and renewal SMS dates; 12-month policies can also drift by a day when the interval crosses a Gregorian 29 February.
- **Evidence:** both code paths above; `DueDateCalculatorTests` explicitly documents why Gregorian month math is wrong for this domain.
- **Suggested fix:** `endDate = DueDateCalculator.AddPersianMonths(startDate, durationMonths)` (with the same clamp).
- **Confidence:** medium-high (the 12-month motor case is usually correct; non-12 durations and leap crossings are not)

## BR-14 | P3 | `OrgSettings.DueDateRule` is dead configuration — the per-agency due-date rule is in fact a hard-coded constant
- **Rule violated:** «Operational parameters (deadline days, lock scope, **due-date rule**) are **per-agency settings, not constants**.» (CLAUDE.md, "Architecture: never couple to Fanavaran")
- **file:line:** `src/Aqsat.Domain/OrgSettings.cs:16` (field), `src/Aqsat.Api/Controllers/AgencySettingsController.cs:49-50` (returned by GET), `:124-151` (PUT never assigns it), `src/Aqsat.Application/Schedule/DueDateCalculator.cs:16-24` (always `StartPlusNMonthsSameDay`).
- **Defect:** no code path can write `DueDateRule`, and no code path reads it to choose a rule; the column exists purely as decoration returned to the UI.
- **Concrete wrong outcome:** an agency that needs a different due-date convention (the spec lists `DueDateRule` as an operational parameter) cannot configure it, and if a value were ever seeded/imported into that column it would be silently ignored — schedules generated by the wrong rule with no error.
- **Evidence:** grep `DueDateRule` → only the enum, the entity field, the migration column and the settings GET/PUT contract; no consumer.
- **Suggested fix:** either implement the dispatch in `DueDateCalculator` (and persist the field in the PUT) or remove the field from the contract so the UI does not imply configurability.
- **Confidence:** high

## BR-15 | P3 | `CommissionEntry.BasePortion` is written with two different meanings, and neither matches the spec for a policy with a service fee
- **Rule violated:** PHASE-1-SPEC §2.8 «`BasePortion` **this slice's share of NetPremium**»; CLAUDE.md «Marketer commission base is `NetPremium` only».
- **file:line:** `src/Aqsat.Application/Commission/CommissionGenerator.cs:33` and `:45` (`BasePortion = downPayment` / `= installment.Amount` — shares of **TotalReceivable**) vs the edit path `src/Aqsat.Api/Controllers/InstallmentsController.cs:253` (`BasePortion = NetPremium × Amount/TotalReceivable` — the spec's meaning); domain doc `src/Aqsat.Domain/CommissionEntry.cs:25-26`.
- **Defect:** the same field carries `TotalReceivable`-based slices on creation and `NetPremium`-based slices after an edit; for any policy with `ServiceFee > 0` the stored `BasePortion` sums to more than `NetPremium`, and the two write paths disagree.
- **Concrete wrong outcome:** a «جمع BasePortion» per policy/marketer (and any future endorsement recomputation that follows the spec comment) overstates the commission base by exactly the service fee, e.g. NetPremium 10,000,000 + fee 500,000 → Σ BasePortion = 10,500,000 instead of 10,000,000. Amounts (`Amount`) are correct; only the base field drifts, so the error appears in reports that recompute from it.
- **Evidence:** the two assignments above; `tests/Aqsat.UnitTests/Commission/CommissionGeneratorTests.cs:25` asserts `BasePortion == 1_700_000` only for the case `TotalReceivable == NetPremium`, so the divergence is untested.
- **Suggested fix:** store `sliceBasePortion = netPremium × (amount / totalReceivable)` in the generator (and use it consistently in the edit path) or rename the field to `AmountPortion` and document it.
- **Confidence:** high (semantics); medium (business impact)

## BR-16 | P3 | Endorsement recalculation logic (§2.6) does not exist — only the table
- **Rule violated:** PHASE-1-SPEC «**الحاقیه (endorsements)** — niaz #12. **Schema + recalculation logic now**, management UI later» and §2.6 «When `AffectsInstallments`, unsettled installments are recalculated; settled ones are never touched. Commission is recalculated on the new base for future installments only.»
- **file:line:** `src/Aqsat.Domain/Endorsement.cs:8` (the only mention of the behaviour); `src/Aqsat.Infrastructure/Persistence/AppDbContext.cs:46` (table); read-only projection `src/Aqsat.Api/Controllers/PoliciesController.cs:1381-1385`. No service, controller or job writes an `Endorsement` (grep: no `Endorsements.Add`).
- **Defect:** the Phase-1 deliverable's recalculation half is absent; `PremiumDelta`/`ServiceFeeDelta`/`AffectsInstallments` are dead columns.
- **Concrete wrong outcome:** an endorsement backfilled into the DB (which the spec says must be supported) never changes any installment or commission, so the customer's schedule and the marketer's future slices keep the pre-endorsement figures with no warning.
- **Evidence:** grep `AffectsInstallments` → domain + migrations + one DTO only.
- **Suggested fix:** implement `EndorsementService.Apply` (recompute unsettled installments with `InstallmentAmountCalculator`, regenerate future `CommissionEntry` slices on the new `NetPremium`, leave settled rows alone, audit in the same transaction) and unit-test it, even without the UI.
- **Confidence:** high

## BR-17 | P3 | The two most expensive api.ir credit calls are uncached, so a partial-failure retry re-bills the call that already succeeded
- **Rule violated:** «**Cache every api.ir call**: Shahkar forever, credit checks 30 days, IsHoliday until midnight.» (CLAUDE.md rule 26)
- **file:line:** `src/Aqsat.Infrastructure/ApiIr/ApiIrClient.cs:112-153` (`UnpaidChequeAsync`/`ActiveLoansAsync` read no cache and write none) + explicit contract `src/Aqsat.Application/ApiIr/IApiIrClient.cs:57-58` («Never cached, same contract as UnpaidChequeAsync»); caller `src/Aqsat.Infrastructure/Portal/PolicyVerificationService.cs:362-377` (both called unconditionally, one success + one failure ⇒ whole run rejected, `retry-inquiries` calls both again).
- **Defect:** only the aggregate `CreditReport` row is reused (30 days, `PolicyVerificationService.cs:149-156`), so within a single failing chain the per-service results are thrown away.
- **Concrete wrong outcome:** if `ActiveLoans` (6,100 toman) is rejected after `UnpaidCheque` (5,700 toman) succeeded, the retry pays 5,700 **again** for the already-answered cheque lookup, and each further retry spends the pair again (5,700 + up to 6,100) with no credit consumed and no report stored — a repeated, invisible charge on the most expensive endpoints in the account.
- **Evidence:** the two methods and the retry caller above.
- **Suggested fix:** cache each call result (30 days, keyed on national code) in `ApiIrClient` — or persist the successful half on the report and skip it on retry.
- **Confidence:** medium

## BR-18 | P3 | EF's convention FK indexes do not lead with `AgencyId` (rule 3), and several FK indexes are created by convention only
- **Rule violated:** «**`AgencyId` must be the FIRST column of every index.** RLS filters on it in every query; an index without it leading forces a scan.» (CLAUDE.md rule 3)
- **file:line:** generated indexes in `src/Aqsat.Infrastructure/Migrations/20260819115832_InitialCreateV2.cs`: `IX_Policies_VehicleId` (:1245), `IX_Policies_PropertySubjectId` (:1240), `IX_Policies_CustomerId` (:1220), `IX_Policies_ImportBatchId` (:1225), `IX_Policies_InsuranceLineId` (:1230), `IX_Installments_PolicyId` (:1040), `IX_CommissionEntries_PolicyId` (:903), `IX_CommissionEntries_MarketerId` (:898) — all created by EF's FK convention (they appear in no `*Configuration.cs`).
- **Defect:** these indexes are single-column FK indexes with `AgencyId` as a residual predicate, which is precisely the ordering the rule forbids; the explicit `(AgencyId, X)` indexes exist alongside them for some FKs but not for these.
- **Concrete wrong outcome:** under RLS every query carries `AgencyId = SESSION_CONTEXT`, so the planner cannot seek these by tenant — a cross-tenant index scan per lookup on the hottest joins (policy → vehicle, installment → policy), i.e. the performance failure the rule exists to prevent.
- **Evidence:** the migration index list vs the rule; `PaymentConfiguration`/`InstallmentConfiguration` show the intended `(AgencyId, …)` pattern where the authors remembered.
- **Suggested fix:** in `OnModelCreating`, override the FK-convention index generation so every FK index is created as `(AgencyId, FkColumn…)`, or add explicit `HasIndex(AgencyId, X)` for each FK and drop the convention index.
- **Confidence:** high (as a rule violation); medium (real-world impact in this codebase's size)

## BR-19 | P3 | A hard-delete endpoint plus a hard-delete danger zone contradict "No hard deletes"
- **Rule violated:** «**No hard deletes.** `IsDeleted` + `DeletedAt`.» (CLAUDE.md rule 7)
- **file:line:** `src/Aqsat.Api/Controllers/CustomersController.cs:434-476` (`dbContext.Customers.Remove(customer)` at `:472`, after a no-history check) and `src/Aqsat.Api/Controllers/InternalOpsController.cs:240-313` (raw `DELETE FROM …` wipe).
- **Defect:** both paths physically remove rows; the customer one is reachable by any `Policy.Write` holder and its guard only considers 15 hard-coded child tables (a new FK table added later re-introduces an FK-violation path, which is exactly why the rule exists).
- **Concrete wrong outcome:** a "no history" customer's plaintext national ID/name is irrecoverably removed while the tenant's other audit rows survive, so the agency cannot reconstruct who the row was (and any future FK added without a check turns the endpoint into a 500).
- **Evidence:** code above; the endpoint's own comment concedes it is a physical delete.
- **Suggested fix:** soft-delete with `IsDeleted/DeletedAt` and keep the no-history guard only for what may be purged later; move the physical wipe behind the platform-owner danger zone only (documented deviation).
- **Confidence:** high

## BR-20 | P3 | Renewal reminder fires only on the exact single day — one missed run loses the warning permanently
- **Rule violated:** «اعلان‌ها — due dates, overdue, renewals» and «this system is an **early-warning system**» (CLAUDE.md, "What agents actually asked for"); contrast `SmsReminderJob.cs:121-127`, which added a catch-up for exactly this risk.
- **file:line:** `src/Aqsat.Infrastructure/Jobs/RenewalWatchJob.cs:98-104` (`if (daysUntilExpiry != watch.NotifyDaysBefore) continue;`).
- **Defect:** unlike the installment job, the renewal job has no catch-up branch, no lookback and no record that a reminder was skipped.
- **Concrete wrong outcome:** if Hangfire does not run on the single day `daysUntilExpiry == NotifyDaysBefore` (deploy, DB blip, host restart — the exact scenario the installment job was hardened against), the customer and their marketer are never told about the renewal; the watch silently stays `Watching` until expiry.
- **Evidence:** the comparison above vs the installment job's catch-up block; `Program.cs:461-464` schedules it `Cron.Daily` only.
- **Suggested fix:** send when `daysUntilExpiry <= NotifyDaysBefore` and no `(RenewalWatchId, RecipientType)` log exists, i.e. reuse the installment job's idempotency-by-log pattern.
- **Confidence:** high (behaviour); medium (severity depends on job uptime)

---

## Rules verified compliant (statically)

- **Commission base is `NetPremium`, never `TotalReceivable`** — `CommissionGenerator.cs:26` (`netPremium * rate / 100`) and the guard test `CommissionGeneratorTests.cs:28-40` (10,700,000 × 10% = 1,070,000, not 11,200,000 × 10%).
- **Slices proportional to amount, rounding remainder on the last slice** — `CommissionGenerator.cs:37-47`; `InstallmentAmountCalculator.cs:15-26` (`floor` + remainder on last, per §3.2).
- **Rate locked at issuance; historical rates never updated in place** — `PoliciesController.cs:307-334` copies `MarketerRatePercent` onto the policy; `MarketersController.cs:133-141` closes the old rate with `EffectiveTo` and inserts a new row; `CommissionEntry.RatePercent` is copied and never rewritten.
- **Partial default is proportional with no clawback** — commissions activate only on settlement (`PaymentsController.cs:225-241`); nothing deducts from future slices anywhere (grep for negative commission writes: none).
- **Due date = policy start + N Jalali months, same day-of-month, clamped for short months** — `DueDateCalculator.cs:34-49`; covered by `DueDateCalculatorTests` (31 Mordad/Shahrivar, Esfand leap clamp).
- **Holidays shift the deadline, never the due date** — `DueDateCalculator.CalculateSettlementDeadlineAsync` (`:57-72`) shifts only `SettlementDeadline`; `DeadlineRecalculationJob` recomputes the deadline from the immutable `DueDate`; Friday-only checker is a documented owner decision (`PHASE-1-SPEC.md` §6.1).
- **Installment count comes from manual entry/template, never inferred from premium** — `ScheduleRequest.InstallmentCount` (`PoliciesController.cs:947-952`) with only `1..120` and the `MaxInstallments` warning (`:1312-1315`, §"Warn above the configured ceiling"); no inference code exists.
- **Down payment is a free amount, no enforced ratio** — `PoliciesController.cs:1217-1220` validates only `0 ≤ down < TotalReceivable`; `DownPaymentSuggester` is a hint endpoint (`PoliciesController.cs:930-945`) never applied automatically.
- **No discounts; underpayment is always partial** — `InstallmentsController.cs`/`PaymentsController.RecomputeStatus` (`paidAmount >= amount → Settled`, else `Partial`); no discount/waiver entity, column or endpoint exists.
- **A payment is its own entity; allocation oldest-due-first across installments** — `Payment`/`PaymentAllocation` entities; `PaymentAllocator.cs:20-45`; `PaymentsController.cs:138-165`.
- **Installment stays open until fully settled** — every worklist/countdown filters `Status != Settled`; `Installment.Balance = Amount − PaidAmount`.
- **Overpayment flows to the next installment** — `PaymentAllocator` continues through the remaining unsettled rows; explicit allocations validated against each balance (`PaymentsController.cs:324-348`).
- **Idempotent payment recording** — unique index `(AgencyId, InstallmentIdHint, PaidOn, Amount) WHERE IsDeleted = 0` (`PaymentConfiguration.cs:30-32`) plus pre-check and duplicate-key-as-success (`PaymentsController.cs:119-124, 273-283`).
- **Fanavaran policy-report amounts are rials → stored toman (÷10)** — `ImportService.cs:470-495` (`totalPremiumRials / 10m`, fixed, not operator-chosen); generic path converts only when the operator explicitly confirms (`:419`); detected unit is returned by the preview API (`ImportsController.cs:85-92`), though no UI shows it (BR-06).
- **`«اقساطی»` is never used as a classifier** — grep of all 19 hits: only comments, error/UI text and one template description; identification is exclusively `ContractTemplateMatcher.Match` over agency-configured `ContractTemplate.ContractNamePattern` (`ImportService.cs:309`).
- **Multi-line: `VehicleId` nullable, `RequiresVehicle`/`RequiresProperty` enforced in the service layer** — `Policy.cs:17-24`, `PoliciesController.cs:112-120`, seed flags `InsuranceLineSeeder.cs:25-27`; no line forces a vehicle on آتش‌سوزی.
- **Marketer sees only own customers, status-only overdue, no amounts** — `MarketerPanelController.cs:47-68` filters `p.MarketerId == marketer.Id` and returns `CustomerId/FullName/IsOverdue` only; role carries `Marketer.SelfView` alone (`MarketerRoleSeeder.cs:32`).
- **No export/print/copy for marketers** — no xlsx endpoint under `marketer-panel`; nav is permission-gated (`navConfig.ts:16-19,138`); `MarketerPanelPage.tsx` has no export control; the agency-facing exports sit behind `Policy.Write`/`Report.Read` which the marketer role lacks.
- **One marketer, one agency enforced by a unique index** — `MarketerConfiguration.cs:25` (`UX` on `AppUserId` where not null and not deleted).
- **Conditional SMS #2/#3 at send time, no pre-scheduled sequence** — `SmsReminderJob.cs:73-76` selects unsettled installments and checks status/duplicate before each send; only three `ReminderLog` write sites exist (job, manual send, renewal) and no queued reminder sequence.
- **SMS cost constant is single-sourced** — `SmsPricing.cs:8` (115 toman) used by preview and reports; manual send capped at 200 recipients (`SmsController.cs:33,54-64`).
- **GUID non-clustered PK + clustered `BizId` identity; RowVersion on every entity; soft delete only (except BR-19); global `DeleteBehavior.Restrict`** — `AqsatEntityConfiguration.cs:17-36`, `SoftDeletableEntity.cs:9-12`, `AppDbContext.cs:276-293`.
- **Audit: append-only table, `PolicyId` on every row, written in the same transaction by the `SaveChangesAsync` override, human-readable description composed at write time, `[AuditSensitive]` values recorded as "changed"** — `AppDbContext.cs:144-262`; entities implement `IAuditableEntity.PolicyId` (`Policy.cs:126`, `Installment.cs:34`, `CommissionEntry.cs:40`).
- **RLS security policy exists for the agency-owned tables, added incrementally with each migration** — `20260819121257_AddRowLevelSecurity.cs:48-54` plus per-table `ADD BLOCK PREDICATE` in every follow-up migration.
- **No empty `catch` in C# and no empty-list-for-error in the backend** — grep for empty catch blocks: zero; error paths return Persian `ProblemDetails` or throw (`GlobalExceptionHandler`); the only empty-catch violations are in the frontend (BR-09).
- **Commission "Σ slices == totalCommission" guard genuinely holds at generation** — `CommissionGenerator.cs:40-47` puts the remainder on the last slice; asserted by `CommissionGeneratorTests.cs:9-26`. (It is the *edit* path that breaks it — BR-03.)

## Rules not verifiable statically (need runtime/DB check)

- **RLS actually isolating tenants in the deployed database** — the predicate function, `SESSION_CONTEXT` stamping and per-table block predicates must be exercised against two real agencies (the SQL is present; behaviour is not provable from source).
- **Whether production agencies have `ContractTemplate` rows** — BR-04's severity depends on real data; if a fresh agency imports before configuring templates, the misclassification is silent by construction.
- **Real premium magnitudes for the currency heuristic** (`ImportPreviewDetector.cs:82-85`, threshold 5,000,000) — the "LikelyRials vs LikelyToman" split can only be judged against real files.
- **Actual cartable/source unit for non-Fanavaran agencies** — rule 19 asserts rials; the generic import lets the operator override, which only real files can settle.
- **Whether `api.ir` SendSms trust level is granted** (api.ir account permission) and the real per-call billing for a partial-failure retry (BR-17).
- **Deployed DB schema vs migrations**: whether `AgencyId`-leading indexes and the unique payment idempotency index exist with `IsClustered`/`WHERE` filters exactly as scripted (no build/apply possible in this sandbox).
- **Cheque lifecycle impact on settlement/commission** — a cheque recorded as a payment settles the installment and activates commission before clearance (`PaymentsController.cs:184-210`); whether that matches the agency's intended cash definition, and whether every bounce path reverses it, needs a live/payment-gateway run.
- **Hangfire uptime**: BR-07 and BR-20 only bite when a daily run is skipped; observe the job history in the deployed instance.
- **Endorsement/الحاقیه backfill presence in real data** (BR-16) and **`OrgSettings.DueDateRule` values in the deployed DB** (BR-14) — both are only observable in a live database.

_Environment note: this sandbox cannot run the C# compiler or tests, so no assertion in this report relies on execution; every finding was verified by reading the cited call paths._

# API review — src/Aqsat.Api (controllers, contracts, Program.cs, middleware, hubs, hangfire)

Reviewer: **review-api** (read-only; no build/test execution — C# compiler child process is blocked in
this sandbox, and `git` is unavailable). Every finding below was verified by reading the code path and
grepping call sites across `src/aqsat-web/src`, `tests/`, `docs/`. Scope: `src/Aqsat.Api/**` only;
other layers were read as evidence. Highest severity first. 15 findings + 3 dead-code blocks.

---

## A1 | P1 | authorization | `src/Aqsat.Api/Controllers/InstallmentsController.cs:30,53,79` and `src/Aqsat.Api/Controllers/PoliciesController.cs:28,831-832,1324-1325,1361-1362` (also `AgencyCommissionRatesController.cs:19,22,35`, `PolicyNumberSettingsController.cs:21,24,38`)
**Defect:** an action-level `[Authorize(Policy = Permissions.PolicyRead)]` cannot relax a class-level `[Authorize(Policy = Permissions.PolicyWrite)]` — ASP.NET Core AND-combines every `IAuthorizeData` on the endpoint, so the "read" actions demand *both* permissions.
**Concrete failure mode:** any role holding only `Policy.Read` (which the UI explicitly supports — `navConfig.ts:65` «فهرست اقساط» and `:48` «فهرست بیمه‌نامه‌ها» are declared `requiresPermission: "Policy.Read"`) sees the menu entry, opens it, and every request 403s: `GET /api/installments`, `/api/installments/counts` (Today dashboard worklist), `GET /api/policies`, `/api/policies/{id}/file`, `/api/policies/{id}/receipt-status`. Same composition bug in the settings group: `navConfig.ts:213,215` gate «کدهای بیمه‌نامه» / «کارمزد از بیمه‌گر» on `Settings.Write`, but `PolicyNumberSettingsController` / `AgencyCommissionRatesController` are class-level `Policy.Read`, so even their POSTs require both → a settings-only role cannot save those pages at all.
**Evidence:** class attributes at the cited lines; `Program.cs:152-160` builds one policy per permission and the framework combines all of them; `tests/.../PlatformPaymentEndpointTests.cs:68` documents that DevSeeder grants `managerRole` *every* permission in `Permissions.All`, so no endpoint test ever exercises a reduced role on these routes (grep for `PolicyRead` in `tests/` returns only platform-denial and role-management tests — none calls `GET /api/policies` or `/api/installments` with a read-only role).
**Fix:** delete the class-level attribute and put an explicit `[Authorize(Policy = ...)]` on every action (or keep class-level `Policy.Read` and add `Policy.Write` only to write actions).
**Confidence:** high.

## A2 | P1 | security / dead code | `src/Aqsat.Api/Controllers/InternalOpsController.cs:38-40,115,141-176`
**Defect:** a `[AllowAnonymous]` destructive endpoint (`POST /api/internal-ops/agency-wipe`) that disables the RLS security policy, `NOCHECK`s every FK and deletes an entire agency subtree is still compiled into the production API, and unlike every other secret-gated endpoint it has **no rate-limit policy**.
**Concrete failure mode:** (a) the file's own header says it is temporary tooling for the 2026-10-06 wipe and "removed from the build immediately after" — it is not, so production carries a remote-triggerable tenant wipe whose only guard is `X-Ops-Secret` = `Platform:BootstrapSecret`; (b) that shared secret is brute-forceable without limit here, whereas the endpoint that also accepts it (`OwnerBootstrapController`, `Program.cs:211-217`) is throttled to 5/hour — the wipe endpoint is the easier oracle; (c) it turns `dbo.AgencyAccessPolicy` OFF for the duration of the transaction (`:141`), so any failure path that cannot re-assert it leaves RLS disabled.
**Evidence:** `[AllowAnonymous]` on the controller, no `[EnableRateLimiting]` anywhere in the file; `Program.cs:188-217` defines `login`/`portal`/`bootstrap` policies but no policy for this route; only caller is `tests/Aqsat.UnitTests/InternalOps/InternalOpsWipeEndpointTests.cs` (no frontend / docs reference — grep for `agency-wipe` returns only the controller and that test).
**Fix:** delete `InternalOpsController` + `InternalOpsWipeEndpointTests` (the wipe has already run per the header), or at minimum compile it out of Release and attach the `bootstrap` policy.
**Confidence:** high.

## A3 | P1 | scope / error semantics | `src/Aqsat.Api/Controllers/PortalInvitationsController.cs:50-63`
**Defect:** `GET /api/portal/invitations/customer/{customerId}` never checks that `customerId` is inside the caller's scope — it just filters by `CustomerId`, so RLS silently returns an empty set.
**Concrete failure mode:** an operator in agency B opens a customer-file URL with agency A's customer id (a stale tab, a pasted link, a copied JSON): the endpoint answers **200 `[]`** instead of 403/404, i.e. exactly the "blank page looks like no data" failure CLAUDE.md rule 15/17 forbids, while the sibling `GetCreditReport` in the same controller (`:71-79`) correctly calls `scopeGuard.EnsureExistsInScopeAsync<Customer>` and 404s.
**Evidence:** `[..].Where(i => i.CustomerId == customerId)` with no existence/scope guard; `PortalInvitationService.CreateForCustomerAsync` is guarded but the read path is not; `IScopeGuard` is injected (`:27`) and used 20 lines below for the same customer id.
**Fix:** add the same `scopeGuard.EnsureExistsInScopeAsync<Customer>(customerId, ct)` + `NotFound()` preamble used by `GetCreditReport`.
**Confidence:** high.

## A4 | P1 | scope / money | `src/Aqsat.Api/Controllers/MarketersController.cs:187-226` (payout row at `:210-221`)
**Defect:** `POST /api/marketers/{id}/commissions/pay` writes a `CommissionPayout` using the caller-supplied `CashBoxId` / `BankAccountId` / `MethodType` / `PaidOn` with **no validation and no scope check**, unlike every other money-writing endpoint.
**Concrete failure mode:** a manager (or a request replay) posts `cashBoxId` = a cash box belonging to another agency or a deactivated box: the FK succeeds silently (CLAUDE.md rule 11 — an invisible row is a valid FK), so cash leaves a box that the agency's own balance/movement views (`CashFlowController`) never see, and the entry is marked `Paid` with no undo. A non-existent GUID reaches SQL as error 547 → unhandled `DbUpdateException` → 500 (English/infra error, not the Persian 400 the surrounding code always produces). An inconsistent pair (bank-transfer method + cash box) is accepted as-is.
**Evidence:** compare `PaymentsController.cs:104-117` (`OperatorPaymentValidator.Validate` + `CashBoxExistsAsync` + `BankAccountExistsAsync`, both RLS-scoped) and `PoliciesController.cs:1053,1105`; `MarketersController` has no equivalent, and `PaidOn` is used raw (`:216`).
**Fix:** run the payout through `OperatorPaymentValidator.Validate` and the same `CashBoxExistsAsync`/`BankAccountExistsAsync` scope checks, and validate `PaidOn` with `PaymentDateValidator`.
**Confidence:** high.

## A5 | P1 | data safety | `src/Aqsat.Api/Controllers/AgencySettingsController.cs:349-409`
**Defect:** the agency data-wipe runs seven independent `ExecuteUpdateAsync` bulk statements plus the audit insert with **no transaction**, and it wipes only a subset of the agency's operational tables.
**Concrete failure mode:** a timeout/deadlock/command failure after statement 3 leaves the agency in a half-wiped state (payments soft-deleted, installments still open) with **no audit row at all**, because the audit entry is added last (`:393-406`) — an unrecoverable and unattributable state for that agency. A successful run also leaves `PaymentCheques`, `CommissionPayouts`, `GatewayTransactions`, `Expenses`, `InsurerRemittances`, `RenewalWatches`, `RiskAssessments`, `ImportBatches` intact, so after "پاک‌سازی کامل" the Cheques page (`ChequesController` uses `IgnoreQueryFilters` on `PaymentCheques`) and the P&L (`ReportsController.cs:237-254` reads `Expenses`/`CommissionPayouts`) still show rows for the deleted policies.
**Evidence:** no `BeginTransactionAsync` in the method (every other multi-write path in the codebase uses one — `CustomersController.cs:441`, `PoliciesController.cs:199`, `OwnerBootstrapController.cs:82`); the doc comment claims "Wipes every operational record ... policies, installments, payments/allocations, collateral, and commission entries".
**Fix:** wrap the seven updates + audit insert in one `BeginTransactionAsync`, and add the missing agency-scoped tables to the wipe list (or narrow the claim/UI copy).
**Confidence:** high.

## A6 | P2 | rules violation (schema) | `src/Aqsat.Api/Controllers/CustomersController.cs:437-476`
**Defect:** `DELETE /api/customers/{id}` performs a **physical** delete (`dbContext.Customers.Remove(customer)`) of a customer row when it has no history — CLAUDE.md rule 7 ("No hard deletes. `IsDeleted` + `DeletedAt`") has no documented exception for customers.
**Concrete failure mode:** an operator confirms the delete in «فهرست مشتریان» (the list exposes `deletable` and the UI calls this route); the row is gone from the database with only a synthetic audit entry, so no restore/undo path exists and the audit trail can no longer resolve `EntityId` to a row. Grep of `docs/` and `CHANGELOG.md` for «حذف فیزیکی / hard delete / حذف مشتری» returns **zero** hits, so this is not an owner-approved carve-out like the ones documented elsewhere.
**Evidence:** `dbContext.Customers.Remove(customer)` at `:472`; `FindCustomerIdsWithoutHistoryAsync` deliberately includes `IgnoreQueryFilters` so soft-deleted rows count as history, proving the code is aware of the soft-delete model it bypasses.
**Fix:** soft-delete (`IsDeleted`/`DeletedAt`) plus keep the "no history" guard, or get the owner to record the exception in CLAUDE.md alongside the rule.
**Confidence:** high (rule violation); medium on whether the owner has verbally approved it — Lead should confirm.

## A7 | P2 | pipeline | `src/Aqsat.Api/Program.cs:540`
**Defect:** `app.MapFallbackToFile("index.html")` is registered with no `/api` exclusion, so any GET under `/api/...` that matches no controller returns **200 with the SPA's HTML** instead of 404.
**Concrete failure mode:** a renamed/removed endpoint (e.g. the dead ones in A15), a typo in a route, or a client on an older version calls `/api/policies/xxx`: the response is 200 + `text/html`. `lib/api.ts:96-122` then does `response.json()` on an HTML body, which throws a raw `SyntaxError` outside the `ApiError` path (the user gets no Persian message and no "not found" signal), and `POST`/`PUT` to an unknown path still 404 only because they aren't GET — so behavior differs by verb.
**Evidence:** `MapControllers` (`:351`) is followed by `MapHealthChecks` (`:524`) and then the catch-all; no `app.Map("/api/{**rest}", ...)` 404 guard exists; `RequestMetricsMiddleware` comments even note static files go through the pipeline.
**Fix:** before `MapFallbackToFile`, map `app.Map("/api/{**path}", () => Results.NotFound())` (or `MapFallbackToFile("{*path:nonfile}")` plus an explicit `/api` 404 endpoint).
**Confidence:** high.

## A8 | P2 | rate limiting | `src/Aqsat.Api/Program.cs:179-217` (policies at `:188-194` login=10/min, `:199-205` portal=20/min, `:179-186` global=300/min)
**Defect:** every limiter partitions on `Connection.RemoteIpAddress` alone, with limits tuned for a per-user client; on Iranian mobile carriers thousands of subscribers share one CGNAT public IP, and agency offices sit behind one NAT.
**Concrete failure mode:** (a) `portal` = 20 req/min per IP covers the whole anonymous customer portal *including the PSP callback GET/POST routes* (`PortalPublicController.cs:29` applies the policy at class level) — legitimate customers on the same carrier IP get 429 on `/{token}` and, worse, on `/{token}/callback`, so a paid transaction is never finalized from the browser; (b) `login` = 10/min/IP blocks an entire office/NAT from logging in while a distributed attacker gets unlimited attempts *per account* (no per-account throttle exists in `AuthController.Login`); (c) `global` = 300/min/IP is below what ~20 users of one agency office generate on a cold dashboard load (Today page fires ≈10 parallel GETs, plus 1/min polling from `NotificationBell`/`CreditChip` and 4 endpoints/30s on monitoring pages).
**Evidence:** `RateLimitPartition.GetFixedWindowLimiter(httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown", ...)` in all four policies; `PortalPublicController` class-level `[EnableRateLimiting("portal")]`; no user-id/org partition anywhere in the file.
**Fix:** key the portal/login partitions on `{IP + path-token/user-hash}` or raise the portal allowance materially and exempt the callback routes (`[DisableRateLimiting]`), and add a per-account login counter.
**Confidence:** high on the mechanism, medium on the exact production traffic levels.

## A9 | P2 | dead feature (ops) | `src/Aqsat.Api/Hangfire/PlatformOwnerDashboardFilter.cs:17-23` + `Program.cs:434-437`
**Defect:** `/hangfire` is authorized only from `HttpContext.User` claims, and the JWT is available to the app exclusively as an `Authorization: Bearer` header (or, for `/hubs` only, `?access_token`, `Program.cs:136-145`) — a browser navigation to `/hangfire` can therefore never be authenticated, so the dashboard is unreachable.
**Concrete failure mode:** the Platform.Owner clicks a `/hangfire` link (or bookmarks it): `UseAuthentication` sees no token, `UseAuthorization`/`ScopeResolutionMiddleware` leaves `User` anonymous, the filter returns false → the owner can never see job history, retries, or failures in the UI. The comment claiming "a Platform.Owner JWT required" describes a state the transport cannot deliver.
**Evidence:** only token-extraction paths are the default JWT bearer handler (header) and the `/hubs` query-string exception; no cookie scheme, no query/cookie handling for `/hangfire` anywhere (`grep -i hangfire` over `src/` returns only `Program.cs`, this filter and `MonitoringController`).
**Fix:** either accept a short-lived one-time `?token=`/cookie for the dashboard path (as `/hubs` does) or drop the dashboard and rely on `GET /api/monitoring/jobs` (already implemented and reachable).
**Confidence:** high.

## A10 | P2 | error semantics / audit | `src/Aqsat.Api/Controllers/LocksController.cs:42-44,63-117`
**Defect:** `Acquire` persists a client-supplied `request.EntityType` string without an allow-list, and `ForceRelease` blindly maps that stored string in a `switch` whose default **throws** — after the lock has already been released.
**Concrete failure mode:** any authenticated user calls `POST /api/locks/acquire` with `entityType: "Customer"` (or "foo"); a manager later force-releases that lock: `RecordLockService.ForceReleaseAsync` commits the release, then `ResolvePolicyIdAsync` (`:109-117`) hits `_ => throw new InvalidOperationException` → 500 to the manager, `AuditEntry` (rule 29, mandatory for this action) is never written, and the previous holder's `LockRevoked` SignalR notification is never sent. The request's own 400-handling for `Reason` shows the endpoint intends Persian 400s, not 500s.
**Evidence:** `Acquire` passes `request.EntityType` straight into `AcquireOrRenewAsync` (`:42-44`); the only entity types handled are `Policy`, `Installment`, `Collateral`; the audit + hub call sit after the throwing call (`:78-104`).
**Fix:** validate `entityType` against the supported set on `Acquire` (400 otherwise) and make `ResolvePolicyIdAsync` return `Guid.Empty` with a logged warning instead of throwing on force-release.
**Confidence:** high.

## A11 | P2 | API contract (pagination / totals) | `Controllers/InstallmentsController.cs:33,68` · `PoliciesController.cs:891` · `CustomersController.cs:415-423` · `AuditLogController.cs:44-48` · `CollectionContactsController.cs:67-70` · `ImportsController.cs:45-49`
**Defect:** every one of these list endpoints silently truncates at a hard cap (`Take(300)`, `Take(100)`, `Take(200)`) and returns a bare array with **no total count and no truncation marker**, so a full result set is indistinguishable from a capped one.
**Concrete failure mode:** an agency with ~960 installments due a month accumulates thousands of open rows; `GET /api/installments` returns the first 300 ordered by due date and the worklist page shows exactly 300 rows with no pager and no "of N" — the agent believes the rest do not exist (CLAUDE.md rule 15 / UI rule "every list shows a total count"). Same for the policies list (300), the customer search (100 — a common name silently hides matches), audit log (200) and mismatches (300). Notably `InstallmentsController.Export` *does* state its cap (`:160-164`), proving the list path is the omission.
**Evidence:** cited `Take(...)` with no `CountAsync`/`total` in the DTOs (`IReadOnlyList<...>` returns); only `CollectionsReportController.cs:41-51` and `AgenciesManagementController.cs:48-73` return a `totalCount` in a page DTO.
**Fix:** return `{ total, items }` for these lists (as `CollectionsReportPageDto` does) or at minimum append an explicit truncation notice and expose `?page`.
**Confidence:** high.

## A12 | P2 | error semantics | `Controllers/ChequesController.cs:32-36` · `PaymentChequesController.cs:41-44` · `InstallmentsController.cs:359-362,397-401`
**Defect:** an unparseable `status`/`urgency` query value is silently ignored and the unfiltered list is returned, i.e. the response looks like "this filter matched everything".
**Concrete failure mode:** `GET /api/cheques?status=cleared `(lowercase enum mismatch is fine, but `status=Paid`, `status=Bouncedd`, or a Persian label sent by a future client) returns every cheque while the UI chip says «برگشتی» — the user reads the result as filtered. `GET /api/installments?urgency=Criticalx` returns all 300 rows. This contradicts the same file's deliberate 400 for an unknown `filter` (`InstallmentsController.cs:61-64`) and CLAUDE.md rule 15.
**Evidence:** `Enum.TryParse(..., out var parsedStatus)` result discarded, no else-branch, in three controllers; the `filter` parameter in `InstallmentsController` is the only one with the correct error path.
**Fix:** after `TryParse` fails, return `ValidationProblem(`مقدار «...» برای فیلتر وضعیت شناخته‌شده نیست.`)` — mirroring `TryNormalizeFilter`.
**Confidence:** high.

## A13 | P2 | security / atomicity | `src/Aqsat.Api/Controllers/SignupController.cs:39-69` and `:71-152`
**Defect:** (a) the anonymous OTP endpoint distinguishes "mobile already registered" (`:56-60`) from success, so it is a user-enumeration oracle even though the comment right above says OTP is held back specifically so nobody can probe which numbers exist; (b) `Signup` creates the organization, the user and the membership in **three separate `SaveChangesAsync` calls with no transaction** and the uniqueness check is a check-then-insert.
**Concrete failure mode:** (a) anyone can test whether a mobile number has an account (and trigger real billable SMS traffic toward non-members is prevented, but the response still leaks existence); (b) a failure after the organization insert (`:131-133`) leaves a pending agency with no manager, and two concurrent submissions for the same mobile can both pass `mobileTaken` and then create two AppUsers (or fail at the membership insert with an orphan agency).
**Evidence:** three sequential `SaveChangesAsync` at `:133, :143, :146`; `MobileNumberValidator`/`mobileTaken` dance at `:56-60` and `:91-95`; comment at `:54-55` states the intent that the check must not enable probing.
**Fix:** wrap the three inserts in one transaction and return the same generic `{ sent: true }` for both taken/not-taken (deliver the "already registered" fact by SMS instead); enforce uniqueness with the unique index and catch `DbUpdateException`.
**Confidence:** high.

## A14 | P2 | test coverage (permission matrix) | `tests/Aqsat.UnitTests/**` (`DevSeeder` role) vs `src/Aqsat.Api/Program.cs:152-160`
**Defect:** the seeded manager role used by the whole endpoint suite holds **every** permission, so no test exercises the permission boundary that the UI's `requiresPermission` metadata depends on; A1 (and any future missing/over-broad policy) is structurally invisible to CI.
**Concrete failure mode:** shipping a change that (like A1) over-restricts a read endpoint passes the entire suite while breaking every read-only staff account in production; conversely a missing policy on a write endpoint would also pass, since the only reduced-role tests are platform-denial cases (`PlatformPaymentEndpointTests.cs:313`, `ApiIrSettingsEndpointTests.cs:142`).
**Evidence:** `PlatformPaymentEndpointTests.cs:68` comment: "DevSeeder grants managerRole every permission in Permissions.All"; grep of `Permissions.PolicyRead`/`PolicyWrite` in `tests/` finds no reduced-role call to any agency read/write endpoint.
**Fix:** add a small table-driven test that, per controller action, seeds a role with exactly the permission the nav declares and asserts 200, and a second role without it asserting 403.
**Confidence:** high.

---

## Dead code (verified zero-reference)

## D1 | P2 | dead endpoint (destructive) | `Controllers/InternalOpsController.cs:38-40`
Same as A2: temporary production-wipe tooling shipped in the build. Evidence of zero product reference: grep `agency-wipe` across the repo returns only the controller and `tests/Aqsat.UnitTests/InternalOps/InternalOpsWipeEndpointTests.cs`; no frontend caller, no docs reference, `docs/TASKS.md` has no phase item for it. **Deletion is safe** once the corresponding test file is removed.
**Fix:** delete the controller + test. **Confidence:** high.

## D2 | P3 | dead endpoints (no UI caller, no test, or test-only) | listed per endpoint
Proven unused via grep of the exact route string and the action name in `src/aqsat-web/src`, `tests/`, `docs/`:
| endpoint | file:line | frontend | tests | docs |
|---|---|---|---|---|
| `POST /api/policies/schedule-batch` | `PoliciesController.cs:954` | 0 | 0 | 0 |
| `PUT /api/policies/{id}/agency-commission` | `PoliciesController.cs:596` | 0 (PolicyFilePage only uses `mark-pending-confirmation`/`confirm`, `PolicyFilePage.tsx:126,131`) | 0 | 0 |
| `GET /api/_diagnostics/payment-write-probe` | `DiagnosticsController.cs:16` | 0 | 1 (its own probe test, `AuthenticationTests.cs:92-112`) | 0 |
| `GET /api/monitoring/slow-queries` | `MonitoringController.cs:149` | 0 | 0 | 0 |
| `GET /api/agency/credits/history` | `AgencyCreditController.cs:38` | 0 (`CreditChip.tsx:55` only calls `/balance`) | 0 | 0 |
| `GET /api/platform/updates/{runId}` | `PlatformUpdatesController.cs:240` | 0 (page uses `status`/`packages`/`history`/`current`, `PlatformUpdatesPage.tsx:84-88`) | 0 | 0 |
| `GET /api/payment-cheques` | `PaymentChequesController.cs:26` | 0 (the list page calls `GET /api/cheques`, `ChequesListPage.tsx:74`) | 0 (tests only `PUT .../status`) | 0 |
| `POST /api/imports/preview`, `POST /api/imports/commit` | `ImportsController.cs:58,113` | 0 (UI only calls `/imports/fanavaran/commit`, `FanavaranImportPage.tsx:70`) | 0 | 0 |
| `PUT`/`DELETE /api/contract-templates/{id}` | `ContractTemplatesController.cs:57,82` | 0 (page only GET+POST, `ContractTemplatesPage.tsx:22,34`) | 0 | 0 |
| `GET /api/collection-contacts` | `CollectionContactsController.cs:30` | 0 (only `POST` from `LogContactDialog.tsx:65`) | 2 (`CollectionContactsEndpointTests`) | 0 |
| `GET /api/customers/{id}/open-installments` | `CustomersController.cs:580` | 0 | 1 (`OpenInstallmentsEndpointTests.cs:74`) | 0 |
| `POST /api/payments/batch` | `PaymentsController.cs:37` | 0 | 2 (`ChequeGuardEndpointTests.cs:159`) | 0 |
**Deletion safety:** the eight endpoints in the first block are safe to delete outright. The four marked "tests only" need their tests deleted/retargeted in the same change — they are reachable API surface but no shipped client uses them.
**Fix:** delete the eight dead actions; decide with the Lead whether the four test-only actions are intended product surface (if yes they need a UI or an explicit doc note; if no, remove action + tests). **Confidence:** high.

## D3 | P3 | dead contracts / fields | `Contracts/PolicyScheduleContracts.cs:12,14` · `Contracts/MonitoringContracts.cs:48` · `Contracts/AgencyManagementContracts.cs:14-19` · `Contracts/ImportContracts.cs:3,7-10,18` · `Contracts/ImportContracts.cs:12`
**Defect:** these DTOs exist only to serve the dead endpoints above, so they are dead types.
- `BatchScheduleItem` / `BatchScheduleResultDto` — only `PoliciesController.ScheduleBatch` (dead).
- `SlowQueryDto` — only `MonitoringController.SlowQueries` (dead).
- `AgencyCreditHistoryDto` / `AgencyCreditTransactionDto` — only `AgencyCreditController.GetHistory` (dead); no frontend type exists (`grep AgencyCreditHistory` in `src/aqsat-web/src` → 0).
- `ImportPreviewColumnDto` / `ImportPreviewResponse` / `ImportCommitMeta` — only the dead `/imports/preview` + `/imports/commit`.
Also **dead metadata**: `Program.cs:167-168` tags the database check `tags: ["ready"]`, but `MapHealthChecks("/health")` (`:524`) has no `HealthStatusCodes`/tag predicate, so the tag is never consumed.
**Fix:** delete alongside D2; either filter the health endpoint by `"ready"` or drop the tag. **Confidence:** high.

---

## Other defects (lower severity)

## B1 | P3 | correctness (badge vs list) | `Controllers/NavBadgesController.cs:36-37` vs `Controllers/ChequesController.cs:25-74`
**Defect:** the «چک‌ها» sidebar badge counts only `PaymentCheques` with `Held/AtBank`, but the page it opens merges guarantee cheques (`Collateral`, `Type == ChequeSayadi`) with payment cheques — and the file's own comment asserts "the badge can never disagree with the list it opens".
**Concrete failure mode:** an agency that mainly holds صیادی guarantee cheques sees badge `0` while «چک‌های پیشِ رو» lists 12 rows (and vice-versa when the due-date horizon is applied, since the badge ignores `DueDate`). Misdirects exactly the early-warning signal the product exists for.
**Fix:** compute the badge from the same union predicate as `ChequesController.List` (both sources, Held/AtBank). **Confidence:** high.

## B2 | P3 | validation symmetry (export) | `Controllers/ReportsController.cs:55-65`
**Defect:** `GET /api/reports/pnl/export` parses `basis` (`:60`) but omits the `to < from` guard that `GET /api/reports/pnl` performs (`:33-36`), so the two routes disagree on what they accept.
**Concrete failure mode:** a client (or a Jalali→ISO mix-up in the date picker) sends `from=2026-10-01&to=2026-09-01`: the JSON endpoint returns the Persian 400 "بازهٔ تاریخ نامعتبر است", but the export silently downloads a plausible-looking empty xlsx — the agent archives a zero-profit report instead of seeing the error.
**Fix:** hoist the range check into `ComputeAsync` (or call the same guard from `Export`). **Confidence:** high.

## B3 | P3 | error semantics | `Controllers/AgingReportController.cs:76-83`
**Defect:** `Export` calls `Get(ct)` and, if the result is not `OkObjectResult`, returns a bare `StatusCode(500)` with an **empty body** — no ProblemDetails, no Persian message, no log.
**Concrete failure mode:** any future change that makes `Get` return a non-200 (a validation branch, a policy denial re-plumb) produces an opaque 500 with `text/plain`-less empty payload; `lib/api.ts:96-113` then falls back to «خطای غیرمنتظره رخ داد.» with no diagnosable cause. It also serialises the whole report twice rather than failing fast.
**Fix:** have both actions share a private `ComputeAsync` and return `Problem(...)` on failure. **Confidence:** high.

## B4 | P3 | SignalR isolation | `src/Aqsat.Api/Hubs/PresenceHub.cs:36-59,111-113`
**Defect:** presence groups are named `"{entityType}:{entityId}"` with **no agency discriminator**, and `Enter`/`SetEditing`/`Heartbeat` never verify that the client-supplied entity belongs to the caller's agency (they only verify membership in `agencyId`).
**Concrete failure mode:** if an entity GUID of agency A leaks (it appears in URLs, in a shared screenshot of a record tab, or in a copied payload), a user of agency B can `Enter`s that `entityType:entityId` group and receives `PresenceChanged` payloads containing agency A users' display names and editing state; writes are RLS-scoped, but the broadcast fan-out is not. Two agencies referencing the same GUID would even share a group unconditionally.
**Fix:** include `agencyId` in the group name and validate the entity with `IScopeGuard.EnsureExistsInScopeAsync` before joining. **Confidence:** medium (requires a leaked GUID; mechanism is certain).

## B5 | P3 | dead field / contradictory contract | `Controllers/PortalInvitationsController.cs:59-62,133-135`
**Defect:** `ToDto` maps history rows with `smsSent ?? false` while the comment directly above states that null must not be shaped as false ("null-shaped as false is misleading"), so the `SmsSent` field of every `GET /api/portal/invitations/customer/{id}` row is a constant `false`.
**Concrete failure mode:** the customer-file page cannot distinguish "SMS never sent" from "SMS sent at creation", and the DTO field is effectively dead/misleading API surface.
**Fix:** make `SmsSent` `bool?` in `PortalInvitationDto` (or omit it on the list endpoint) and drop the contradictory comment. **Confidence:** high.

## B6 | P3 | untested controllers | `controllers with no endpoint test file`
**Defect:** six controllers ship with no direct endpoint coverage: `ContractTemplatesController` (incl. a DELETE), `InsuranceLinesController` (read by almost every page), `AgencyCreditController` (both actions), `PresenceController`, `SmsController.Log`/`DeliveryReport` (`/api/sms/log`, `/api/sms/delivery-report`), and `ExpenseCategoriesController`'s GET/PUT/DELETE (only its POST is exercised incidentally by expense tests). `MonitoringController`/`NavBadgesController` are covered indirectly.
**Concrete failure mode:** a regression in any of these (e.g. a permission change on `/api/insurance-lines`, the `take` parameter of `AgencyCreditController.GetHistory` which has **no default** and would return 0 rows when omitted) ships unnoticed.
**Fix:** add at least a 200/403 test per action for these six controllers. **Confidence:** high.

---

## Checked and found clean

- **`AgencyId` from the client:** no request DTO or query parameter in `Contracts/` carries `AgencyId`/`OrganizationId` (grep returns only `AuthContracts.cs:7,12` response records and a comment in `ReportsContracts.cs`). Every write path sets `AgencyId = currentUser.ActiveOrganizationId` (spot-checked in `CustomersController`, `PaymentsController`, `CollectionContactsController`, `MarketersController`, `SignupController`, `AgencySettingsController`).
- **`[Authorize]` coverage:** every controller is either class-level authorized or has an attribute on each action; the only anonymous controllers are `AuthController.Login`, `PortalPublicController`, `SignupController`, `OwnerBootstrapController` (explicitly intended) and `InternalOpsController` (A2). `PlatformPaymentController` has no class attribute but all three actions are annotated.
- **Platform isolation:** `MonitoringController`, `RoleManagementController`, `AgenciesManagementController`, `ApiIrSettingsController`, `PlatformSignupSettingsController`, `PlatformUpdatesController` and the platform-payment settings actions are all `Platform.Owner`; `MonitoringController`'s data is intentionally non-agency-scoped, so there is no cross-tenant read.
- **Empty `catch`:** no empty catch block exists anywhere under `src/Aqsat.Api` (grep for `catch {}`/`catch(...) {}` → 0); the remaining catches either rethrow, log, or return a Persian ProblemDetails.
- **Middlewares:** `ScopeResolutionMiddleware` never lets an empty/invalid scope through (403 with Persian body, `Infrastructure/Auth/ScopeResolutionMiddleware.cs:34-97`), `PermissionDeniedMiddleware` records 403s on `/api` only, `MaintenanceModeMiddleware` exempts health/auth/platform/hubs and lets `Platform.Owner` through, and `GlobalExceptionHandler` maps `DbUpdateConcurrencyException` to a 409 with per-field diffs while redacting `[AuditSensitive]`/`byte[]` fields (rule 30).
- **`DatabaseHealthCheck`** opens a real connection and runs `SELECT 1`; scoped `AppDbContext` is resolved inside the health-check scope, and `OperationCanceledException` is not swallowed.
- **`SecurityEventThrottle`** is a correct best-effort one-per-minute-per-key throttle with bounded growth and no unbounded lock contention.
- **Portal token endpoints** are `[AllowAnonymous]` + `[EnableRateLimiting("portal")]` + `[ResponseCache(NoStore)]`; the callback parameter merge and redirect logic contain no open-redirect (base URL comes from configuration, the raw exception text is never put in the URL).
- **P&L / aging / collections cents-and-counts math** (toman internally, Jalali month bucketing, proportional cash-basis ratio, canceled-policy exclusion) reads consistently; `InstallmentsController.Export` states its 5000-row cap honestly.
- **`Program.cs`** culture forcing, JWT key-strength fail-fast, migration `sp_getapplock`, startup seeding idempotency, recurring-job try/catch, `MapInboundClaims = false` + `SubClaimUserIdProvider`, forwarded-header trusting (KnownProxies/KnownNetworks only), CORS confined to Development — all correct.

## Needs Lead verification by building/tests

1. **A1** — the AND-combination behavior of stacked `[Authorize]` attributes: concrete and framework-defined, but it must be confirmed by a test with a `Policy.Read`-only role (cannot compile/run here). This is the single highest-impact finding for real agencies with a read-only accountant role.
2. **A5 / A13** — transaction/partial-failure behavior can only be proven by inducing a mid-sequence SQL failure; code reading shows no transaction.
3. **A2** — confirm with the owner that the 2026-10-06 wipe has actually run before deleting `InternalOpsController` (its own header says it should already be gone).
4. **A6** — confirm whether the physical customer delete is an owner-approved exception to CLAUDE.md rule 7; if yes, the rule text needs the carve-out.
5. **A8** — the CGNAT concern is a deployment/traffic judgement; validate actual 429 rates in production logs (`logs/aqsat-api-*.log`, `MetricsSampler` error-rate) before changing limits.
6. **A9** — verify on the deployed server that `/hangfire` is genuinely unreachable (a reverse proxy could in principle inject an `Authorization` header; nothing in the repo does).
7. **D2** — the four "tests-only" endpoints need a product decision (delete vs wire up) before removal; the other eight are safe.
8. Per-environment: `Deployment:KnownProxies`/`KnownNetworks` must be set behind MonsterASP's proxy, otherwise every client resolves to the proxy IP and all rate-limit partitions collapse into one bucket (amplifies A8).

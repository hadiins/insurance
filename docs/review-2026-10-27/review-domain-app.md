# Review — `src/Aqsat.Domain/**` + `src/Aqsat.Application/**` (+ matching unit tests)

Scope: Domain + Application .cs files, and the unit tests for Commission, Countdown, Installments,
Policies, Numbering, Today, Schedule, Sms, Reports, Import/Imports, Settings, Marketers, Auth,
ApiIr, InputValidation. Read-only review; nothing was built or run (compiler is blocked in this
sandbox). Findings ordered by severity. Line references are to the current worktree.

---

## Findings

**DA-01 | P1 | Numbering | src/Aqsat.Application/Numbering/PolicyNumberParser.cs:25,35-37**
Defect: `Normalize()` rewrites every `-`, `.` and `\` to `/`, but `Parse()` then splits on the
*configured* `format.Separator`; for any separator other than `/` the two disagree and parsing can
never succeed.
Failure mode: `PolicyNumberSettingsController.UpdateFormat` (src/Aqsat.Api/Controllers/
PolicyNumberSettingsController.cs:140-159) accepts any non-empty separator (e.g. `-`, `.`, `،`) —
exactly the "the format is theirs to change, not ours" case in PolicyNumberFormat.cs:5-6. When an
agency switches to `-`: every `PolicyNumberParser.Parse` returns `IsParsed=false`
("انتظار ۴ بخش میرفت، ۱ بخش یافت شد"), so `PnLineCode/PnAgencyCode/PnYear/PnSerial` stay null
(PoliciesController.cs:343/435) and `PolicyNumberBackfillJob` backfills nothing. Because
`PolicyNumberSuggestionService` only looks at `PnIsParsed` rows (:62), it finds no prior serial and
suggests `000001` for *every* issuance after the first — the composed number then collides with the
existing policy's number on the unique index `(AgencyId, PolicyNumber)`
(PolicyConfiguration.cs:35). `Compose()` writes numbers Parse cannot read back, and the
"missing serials" report lists every policy.
Evidence: Normalize -> `/` at :25; split on `format.Separator` at :35-37; seeder default is `/`
(PolicyNumberDefaultsSeeder.cs:37) and the only parser test uses `Separator = "/"`
(tests/Aqsat.UnitTests/Numbering/PolicyNumberParserTests.cs:11), so the non-`/` path is untested.
Suggested fix: normalize to `separator` (or split with `Regex.Split(@"[\/\-.\\]")`), and add a
`Compose(... "-" format)` -> `Parse` round-trip test.
Confidence: high.

**DA-02 | P2 | Commission | src/Aqsat.Application/Commission/CommissionGenerator.cs:33,45**
Defect: `CommissionSlice.BasePortion` is written as the installment's full receivable amount (and,
for the down-payment slice, as the down-payment amount), although the field is documented as
"this slice's share of NetPremium"; Σ BasePortion therefore equals `TotalReceivable`, not
`NetPremium`.
Failure mode: for a policy with a service fee (e.g. NetPremium 10,700,000 + ServiceFee 500,000), the
`CommissionEntry`/`AgencyCommissionEntry` rows created for it carry a base that is 500,000 too
large. Any report/future code that treats `BasePortion` as the commission base overpays the sum by
the service fee — the exact error CLAUDE.md ("marketer commission base is NetPremium only") exists
to prevent. Worse, `InstallmentsController` recomputes the same row with the *correct* semantics
(NetPremium × amount/TotalReceivable, src/Aqsat.Api/Controllers/InstallmentsController.cs:253), so
the column mixes two definitions after any installment edit.
Evidence: Domain doc at src/Aqsat.Domain/CommissionEntry.cs:25-26 ("share of NetPremium");
generator writes `downPayment` (:33) and `amount` (:45); test enshrines it
(tests/.../Commission/CommissionGeneratorTests.cs:25 asserts `downSlice.BasePortion == 1_700_000`);
the only other writer uses the other formula (InstallmentsController.cs:253); no reader of
`BasePortion` exists anywhere in src (grep: only writes + EF precision config).
Suggested fix: compute `BasePortion = round(NetPremium * share, 0)` with the rounding remainder on
the last slice (same pattern as `Amount`), assert `Σ BasePortion == NetPremium` alongside the
`Σ Amount` guard, and correct the test expectation.
Confidence: high.

**DA-03 | P2 | Commission | src/Aqsat.Api/Controllers/InstallmentsController.cs:249-255 (rule owned by src/Aqsat.Application/Commission/CommissionGenerator.cs)**
Defect: the per-installment commission rule has three implementations — `CommissionGenerator`, a
hand-rolled variant when an installment amount is edited (:253-254), and another inline copy for the
single full-policy slice (src/Aqsat.Api/Controllers/PoliciesController.cs:790) — and only the
generator carries the rounding/remainder discipline.
Failure mode: after an agent edits an installment amount, the slice's `Amount` is recomputed with
`BasePortion * RatePercent / 100m` and never rounded, and `BasePortion` is recomputed with a
different formula, so the Task-13 invariant `downShare + Σ instShare == totalCommission` (to the
rial) no longer holds for that policy; repeating the edit can move a slice by sub-toman amounts that
then disagree with the P&L and the marketer panel. CLAUDE.md explicitly requires this asserted.
Evidence: grep `CommissionGenerator.` callers: only PoliciesController.cs:1263/1290 and
AgencyCommissionBackfillJob.cs:60 — the edit path and the full-policy path do not use it; the
"same rounding pattern" comment at PoliciesController.cs:1285-1287 is aspirational, the code
duplicates it.
Suggested fix: add `CommissionGenerator.GenerateForInstallment(...)` / `GenerateFullPolicySlice(...)`
to Application and call them from both write paths; add a test that edits an amount and re-asserts
the rial guard.
Confidence: high.

**DA-04 | P2 | Import | src/Aqsat.Application/Import/ImportDateParser.cs:24-31**
Defect: the parser calls `int.TryParse` on the raw cell text without running `DigitNormalizer.ToLatin`
first, unlike every other parser in the Application layer.
Failure mode: a Fanavaran/cartable workbook whose date cells are text in Persian or Arabic-Indic
digits («۱۴۰۴/۰۵/۰۱» / «١٤٠٤/٠٥/٠١») fails every row with "تاریخ صدور نامعتبر است"; the batch commits
0 of N rows, and the preview detector reports the date column as `Unknown` for the same reason
(ImportPreviewDetector.cs:41-42). This blocks the product's primary data path for that file shape.
Evidence: `DigitNormalizer`'s own doc says Persian/Arabic digits "both appear in copy-pasted
Fanavaran/user input" and must be normalized "as the first step before any parsing"
(src/Aqsat.Application/Common/DigitNormalizer.cs:5-7); every other Application parser does it
(PolicyNumberParser.cs:23, PlateParser.cs:58, NationalIdValidator.cs:68, MobileNumberValidator.cs:19);
`ImportService.Get()` returns `row[idx].Trim()` only (ImportService.cs:371, 437); the only import
fixtures use Latin digits (FanavaranImportServiceTests.cs:47, ImportServiceTests.cs:90); no unit
test references `ImportDateParser` at all (grep over tests: 0 hits).
Suggested fix: `var value = DigitNormalizer.ToLatin(raw?.Trim());` before the split, and add
`ImportDateParserTests` for Persian digits, Arabic-Indic digits, `yyyy/MM/dd`, `yyyy-MM-dd`, and
invalid month/day.
Confidence: high on the code gap, medium on how often real exports use digit-localized text.

**DA-05 | P2 | Import | src/Aqsat.Application/Import/ContractTemplateMatcher.cs:21-23**
Defect: template matching is a raw `StringComparison.Ordinal` `Contains` over unnormalized Persian
text, and the caller does not order the template list, so both the match *rate* and the match
*choice* are fragile.
Failure mode (rate): the 60.6% of installment policies identified by counterparty contract name are
matched only if the export spells it byte-identically to the agency's pattern; Arabic Yeh/Kaf
(`ي`/`ك` vs `ی`/`ک`), a ZWNJ, or a doubled space makes `Contains` fail silently, the row imports with
`IsInstallment=false`, gets no schedule, no commission and never appears in the countdown — the
"loses 80% of records" failure CLAUDE.md dedicates a rule to. (choice): when two patterns both match
(e.g. `اقساطی` plus a longer company name that also contains it), the winner is whichever row EF
returned first (ImportService.cs:176 has no `OrderBy`), so `IsInstallment`/`DefaultInstallmentCount`
can differ between two runs of the same file.
Evidence: Ordinal contains at :23; no normalization call in the class; templates loaded unordered at
ImportService.cs:176; the only test uses literally the same spelling for pattern and data
(FanavaranImportServiceTests.cs:94 and :102 both "تجارت آفرینان تسنیم"), so neither hazard is
covered.
Suggested fix: normalize both sides (`ي`->`ی`, `ك`->`ک`, strip ZWNJ/diacritics, collapse spaces)
before `Ordinal` contains, and order candidate templates deterministically (longest pattern first /
explicit priority column).
Confidence: medium.

**DA-06 | P2 | Domain: payments | src/Aqsat.Domain/Payment.cs:16-18**
Defect: `InstallmentIdHint` is documented as "the installment the agent intended this payment for",
but the same column is deliberately used to store `Policy.Id` for down-payment and full-policy
receipts, with no discriminator and no FK.
Failure mode: every consumer must special-case "payments with no allocations", and a plain
`Join(Installments, p.InstallmentIdHint, i.Id)` silently drops down payments and full-policy
receipts — under-reporting money received. The column the idempotency guarantee depends on
(`PaymentConfiguration.cs:30-32`, unique `(AgencyId, InstallmentIdHint, PaidOn, Amount)`) therefore
points at rows of two different tables, and CLAUDE.md rule 4 ("every FK relationship is a real FK in
the database") cannot be satisfied for it.
Evidence: Payment.cs:16-18; PaymentConfiguration.cs:18-32 has no `HasOne/WithMany` for the hint;
PoliciesController.cs:619-621 ("InstallmentIdHint = policy.Id is safe here") and :1087;
ReceiptsReportController.cs:45-46 and InsurerRemittancesController.cs:46 each document/implement the
special case; ReportsController.cs:176-188 does it again.
Suggested fix: add `PaymentKind` (Installment / DownPayment / FullPolicy) and a nullable real
`InstallmentId` FK plus `PolicyId`; key the dedupe index on `(AgencyId, Kind, InstallmentId/PolicyId,
PaidOn, Amount)`. Migration is required, so needs owner sign-off.
Confidence: high (design defect, not a runtime exception).

**DA-07 | P2 | Dead config / per-agency parameters | src/Aqsat.Domain/OrgSettings.cs:15,16,22,23**
Defect: four persisted per-agency operational parameters have no consumer: `LockScope`,
`DueDateRule`, `DefaultServiceFee`, `ServiceFeeMode`.
Failure mode: an agency owner sets `LockScope = InstallmentOnly` (the product's central lock-out
concept) or `ServiceFeeMode = Percent`, saves successfully, and nothing in the backend changes —
the promise "operational parameters are per-agency settings, not constants" is not implemented for
these four. `DueDateRule` has exactly one member
(src/Aqsat.Domain/Enums/DueDateRule.cs:5) and is never read either, so the enum only exists to be
echoed back.
Evidence: repo-wide grep for `LockScope`, `DueDateRule`, `ServiceFeeMode`, `DefaultServiceFee`:
reads exist only in `AgencySettingsController` (echo/parse, lines 49-56, 104-148) plus EF
migrations/model snapshot; no business-logic reader. Test coverage is a single round-trip assertion
(AgencySettingsEndpointTests.cs:66).
Suggested fix: either wire them (issuance gate reads `LockScope`; service-fee computation reads
`ServiceFeeMode`+`DefaultServiceFee`; due-date generation takes the rule) or remove them from
`OrgSettings`/the settings contract until they are implemented.
Confidence: high.

**DA-08 | P2 | Import / configuration | src/Aqsat.Domain/ContractTemplate.cs:14**
Defect: `ContractTemplate.DefaultInstallmentCount` is stored, edited and displayed, but never used —
the import pipeline resolves only `IsInstallment` and hard-codes `InstallmentCount = 0`.
Failure mode: CLAUDE.md's rule "installment count must come from a template or manual entry" is only
half implemented: an imported installment policy arrives with `IsInstallment=true` and no schedule,
and the agency-configured count (e.g. 9) is ignored, so every imported policy needs a manual
scheduling step and an input the agency already configured. A 180-row import leaves 137 policies in
the un-scheduled state with no use for the configured number.
Evidence: only uses of `DefaultInstallmentCount` are the settings controller DTO/CRUD
(ContractTemplatesController.cs:27,46,54,73-79), the frontend table
(src/aqsat-web/src/features/imports/ContractTemplatesPage.tsx:83), and tests; the import path reads
only `matchedTemplate?.IsInstallment` and comments "InstallmentCount stays 0 here — the actual
schedule … is Task 8's job" (ImportService.cs:306-325).
Suggested fix: either auto-create the schedule at import using `DefaultInstallmentCount` +
`DownPaymentSuggester` (and mark it for review), or remove the field and state in the import preview
that scheduling is manual.
Confidence: high.

**DA-09 | P2 | Commission / reports (two sources of truth) | src/Aqsat.Domain/Policy.cs:86-87**
Defect: agency commission income exists twice — the policy-level snapshot
`Policy.AgencyCommissionPercent/AgencyCommissionAmount` and the event-driven
`AgencyCommissionEntry` rows — and nothing reconciles them.
Failure mode: the accrual P&L reads only the policy column (ReportsController.cs:141, 160, 192),
while the commission screens/backfill use the slice rows; for the same policy the two can differ
(rounding differs: PoliciesController.cs:429/611 stores `NetPremium * pct / 100` unrounded into a
`decimal(18,0)` column, whereas `CommissionGenerator` rounds the total and distributes a remainder
per slice), and an imported policy whose percent is filled in later has slices but had zero income
reported before that. Nobody is alerted when they disagree — there is no guard or test.
Evidence: readers/writers listed above; `AgencyCommissionBackfillJob` generates slices from the same
`AgencyCommissionPercent` (src/Aqsat.Infrastructure/Jobs/AgencyCommissionBackfillJob.cs:27,59), so
two persisted derivations of one number exist; no test asserts
`Policy.AgencyCommissionAmount == Σ AgencyCommissionEntry.Amount`.
Suggested fix: make `AgencyCommissionEntry` the single source (P&L sums slices by `EligibleAt`
status), or add a startup/periodic reconciliation job + a unit test that fails on drift.
Confidence: medium.

**DA-10 | P2 | Schedule | src/Aqsat.Application/Schedule/InstallmentAmountCalculator.cs:15-17**
Defect: the calculator accepts any `financed` amount and returns whole-toman installments, so it
happily produces `0`-amount installments when `financed < installmentCount`; nothing rejects that
combination.
Failure mode: `PaymentAllocator` cannot settle such an installment — `take = Math.Min(remaining,
balance)` is 0, and the `take <= 0` branch skips it (src/Aqsat.Application/Payments/
PaymentAllocator.cs:34-38) — so a zero-amount installment stays `Unpaid` forever: it is counted in
"اقساط معوق"/countdown (CountdownController.cs:32-36), gets reminder SMS (real cost, rule 25) and
its commission slice never becomes payable. The trigger is an agent choosing a down payment within
`N` toman of `TotalReceivable` (down payment is a free amount; PoliciesController.cs:1217 only
checks `0 <= downPayment < TotalReceivable`).
Evidence: no guard in the calculator; the only validation on the write path is the range check at
PoliciesController.cs:1217-1220; tests cover only `financed > count`
(tests/.../InstallmentAmountCalculatorTests.cs).
Suggested fix: reject `financed < installmentCount` (or require each installment ≥ 1 toman) in
`CalculateAmounts` with a Persian message, and add the guard test.
Confidence: high on behaviour, low on frequency (needs a pathological down payment).

**DA-11 | P2 | Tests / untested critical area | tests/Aqsat.UnitTests/Import/** , tests/Aqsat.UnitTests/Numbering/**
Defect: the parsing rules with the largest blast radius have no direct unit tests:
`ImportDateParser`, `ContractTemplateMatcher`, `FanavaranFieldParsers` and `ImportPreviewDetector`
are referenced by zero test files; `PolicyNumberParser` has no `Compose`→`Parse` round trip and no
non-`/` separator case.
Failure mode: DA-01, DA-04 and DA-05 are all invisible to the current suite. The two import tests
assert only end-to-end row counts using a fixture whose dates are Latin and whose contract strings
match the patterns verbatim, so they pass while every localized/renamed input shape silently fails.
Evidence: grep over `tests/**` for `ImportDateParser|ContractTemplateMatcher|FanavaranFieldParsers|
ImportPreviewDetector` → 0 hits; `PolicyNumberParserTests` has 7 tests, all with `Separator = "/"`;
`FanavaranImportServiceTests.cs:47` uses `"1404/05/01"`, :94/:102 use identical spellings.
Suggested fix: add small pure-function test classes for the four Import/Numbering helpers (Persian
digits, Arabic letters, ZWNJ, separator variants, multi-match ordering), and a `Compose/Parse`
round-trip property test.
Confidence: high.

**DA-12 | P3 | Dead code | src/Aqsat.Domain/Installment.cs:25**
Defect: `Installment.RemittedAt` is never assigned and never read.
Failure mode: dead schema that invites a second remittance mechanism — remittance is already
modelled by `InsurerRemittance`/`InsurerRemittanceLine` (src/Aqsat.Domain/InsurerRemittance.cs), so
a future developer "setting RemittedAt" would create two disagreeing answers to "has this
installment been remitted?".
Evidence: repo grep for `RemittedAt` returns only the property declaration, `InitialCreateV2.cs:680`
and the EF designer/snapshot files; zero writes (`RemittedAt =`) and zero reads in src or tests.
Suggested fix: delete the property + a migration dropping the column. Code-level deletion is safe:
no references outside the declaration and generated EF metadata.
Confidence: high.

**DA-13 | P3 | Dead code | tests/Aqsat.UnitTests/UnitTest1.cs:1-10**
Defect: leftover xUnit template test `Test1()` with an empty body — it asserts nothing.
Failure mode: a permanently green test that pads the suite count and models "empty test" as
acceptable; it survives every review because it never fails.
Evidence: whole file is `public class UnitTest1 { [Fact] public void Test1() { } }`; nothing
references the class.
Suggested fix: delete the file. Safe.
Confidence: high.

**DA-14 | P3 | Dead code | src/Aqsat.Domain/Enums/CommissionStatus.cs:8**
Defect: `CommissionStatus.Forfeited` is never assigned or read.
Failure mode: a status whose meaning is "claw back a commission" sits in the model even though the
money rules say "no clawback, no deduction from future commissions"; any status switch/UI built from
the enum must handle a state the business never allows.
Evidence: grep `Forfeited` over src + tests + web → only the declaration (:8); the activation paths
use `Pending/Payable/Paid` only (e.g. PaymentsController.cs:229-241, MarketersController.cs:191-203).
Suggested fix: remove the member (and any UI status map entry). Safe if no data has that value
(DB check recommended).
Confidence: high.

**DA-15 | P3 | Dead code | src/Aqsat.Domain/ImportBatch.cs:9**
Defect: `ImportBatch.FileHash` is written on every import and never read.
Failure mode: it looks like duplicate-upload protection but provides none — dedupe is by
`PolicyNumber` (ImportService.cs:217-219), so re-uploading a *corrected* file re-processes rows and
re-uploading an identical file is only caught per row. Anyone trusting the hash column will build on
a guarantee that does not exist.
Evidence: the only writes are `FileHash = fileHash` (ImportService.cs:189) and a test fixture
(tests/Aqsat.UnitTests/Imports/ImportHistoryEndpointTests.cs:39); zero reads anywhere; EF config
only sets length/required (ImportBatchConfiguration.cs:13).
Suggested fix: use it (refuse/mark "این فایل قبلاً وارد شده است" before parsing) or drop the column;
if kept, document it as write-only provenance.
Confidence: high.

**DA-16 | P3 | Dead code | src/Aqsat.Domain/Marketer.cs:19 ; src/Aqsat.Domain/Enums/MarketerType.cs:5-6**
Defect: `Marketer.Type` is parsed from the request and stored, but no rule reads it.
Failure mode: the docs make "staff vs independent marketer" a security-boundary distinction, yet
nothing distinguishes them: export/print restrictions, view auditing and "one marketer, one agency"
are enforced identically (or not at all) for both, and the frontend hard-codes
`type: "Independent"` for every marketer it creates
(src/aqsat-web/src/features/marketers/MarketersPage.tsx:128), so the column is effectively a constant.
Evidence: `MarketerType.` member access appears nowhere in src (grep); the only uses are the property,
the enum, and `Enum.TryParse` at MarketersController.cs:47; tests set it directly.
Suggested fix: wire it into the marketer access/audit rules (or delete the column + enum member) and
stop hard-coding the value client-side.
Confidence: high.

**DA-17 | P3 | Dead config | src/Aqsat.Domain/PolicyNumberFormat.cs:10,13,14,18**
Defect: `Pattern`, `LineCodeLength`, `AgencyCodeLength` and `IsStrict` are persisted, editable and
returned by the API but never used by parsing or validation.
Failure mode: the settings page promises the API will enforce the format; `Parse` ignores all four,
so a number whose line/agency segments have the wrong length is still accepted as parsed (or, with
`IsStrict`, is not rejected at all). An owner tightening `IsStrict` gets no behavioural change.
Evidence: readers of the format object in src are `PolicyNumberParser` (uses `Separator`,
`YearDigits` only, :35,68), `PolicyNumberSuggestionService` (uses `SerialLength`, `YearDigits`,
:42,51), and `PolicyNumberSettingsController.ToDto` (echo, :172). `LineCodeLength`,
`AgencyCodeLength`, `IsStrict`, `Pattern` appear only in the settings controller's write/echo path
and EF config; the frontend uses them for a preview string
(PolicyNumberSettingsPage.tsx:118-119).
Suggested fix: validate `parts[i].Length == format.*Length` when `IsStrict`, or drop the fields from
the contract/UI.
Confidence: high.

**DA-18 | P3 | Date/clock consistency | src/Aqsat.Application/Common/PaymentDateValidator.cs:11-13**
Defect: `IsValid` uses the static `IranClock.Today()` (system clock) while every other date path
injects `TimeProvider` (`IranClock.Today(timeProvider)`).
Failure mode: the paid-on guard cannot be exercised against a controlled clock. Endpoint tests must
compute expectations from the real `IranClock.Today()` (e.g.
tests/.../InputValidation/InputValidationEndpointTests.cs:120,132), so a test for "payment dated
yesterday is accepted" cannot be made deterministic, and any future fake-clock/diagnostic time
override silently disagrees with the validator (accepts a payment as "not future" that the rest of
the request treats as tomorrow).
Evidence: :11 `private static DateOnly Today => IranClock.Today();`; contrast
InstallmentsController.cs:59, TodayController.cs:51, PaymentsController.cs:78 (callers already have
`TimeProvider` in scope).
Suggested fix: `IsValid(DateOnly paidOn, DateOnly today)` overload passed `IranClock.Today(timeProvider)`
from callers; keep the parameterless one only for non-DI call sites.
Confidence: high.

**DA-19 | P3 | SMS cost | src/Aqsat.Application/Sms/SmsPricing.cs:8**
Defect: the per-SMS toman price is defined twice — `SmsPricing.PerMessageToman = 115m` here and
`ApiIrClient.SendSmsCost = 115m` / `SmsOtpCost = 115m` in
src/Aqsat.Infrastructure/ApiIr/ApiIrClient.cs:24-25 — with nothing tying them together and no test.
Failure mode: the confirm-before-spend preview and campaign cost estimate (SmsController.cs:46,193,
243) use the Application constant while `ApiIrCallLog.CostToman` (and therefore the agency's SMS cost
report/`AgencyStatsDaily`) uses the Infrastructure one. A price change or an OTP-price split applied
to one silently makes the confirmation dialog under-quote the spend the report shows — the cost
control rule 25/26 is the reason both numbers exist.
Evidence: grep `PerMessageToman` / `SendSmsCost`: two independent constants, no test references
either (grep over tests: 0 hits for `SmsPricing`).
Suggested fix: reference `SmsPricing.PerMessageToman` from `ApiIrClient` (single constant) and add a
test asserting the logged cost equals the preview cost for one send.
Confidence: high.

**DA-20 | P3 | Schedule/robustness | src/Aqsat.Application/Schedule/DueDateCalculator.cs:66-69**
Defect: the holiday-shift loop `while (await holidayChecker.IsHolidayAsync(deadline, ct))` has no
iteration cap and never observes `ct` itself.
Failure mode: a checker that answers `true` for a run of dates (a future IsHoliday adapter bug, a
mis-seeded holiday table, or a failing implementation that defaults to "holiday") makes
`CalculateSettlementDeadlineAsync` loop until the caller's token cancels the inner call — and the
loop then continues anyway, so a Hangfire job (DeadlineRecalculationJob) or an HTTP request can spin
indefinitely instead of failing fast.
Evidence: :66-69 — loop condition only; `ct` is forwarded to the checker but not checked in the
loop. The current implementation (Friday-only `WeekendOnlyHolidayChecker`) terminates in ≤6
iterations, so this is latent until the paid api.ir checker is re-enabled (IHolidayChecker.cs:5-11).
Suggested fix: add `if (++guard > 30 || ct.IsCancellationRequested) ...` and throw/stop with a
Persian error instead of looping.
Confidence: high (latent).

**DA-21 | P3 | Commission hardening | src/Aqsat.Application/Commission/CommissionGenerator.cs:26,30-47**
Defect: `Generate` validates only `installments.Count > 0`; it does not validate
`totalReceivable > 0`, `0 <= downPayment <= totalReceivable`, or that the returned amounts are
non-negative.
Failure mode: `totalReceivable == 0` throws `DivideByZeroException` at :32/:43 instead of a domain
error; `downPayment > totalReceivable` (callers are supposed to prevent it but the generator is
public and reused) makes the last (balance-carrying) slice negative; a tiny `totalCommission` with
many slices can also make the last slice negative because `Math.Round(..., ToEven)` may round each
early slice up. All become negative commission rows that the marketer payable total then subtracts.
Evidence: :21-24 only checks the list; no non-negative assertion even though the doc promises a
"guard to the rial"; the only guard test is the single happy path
(CommissionGeneratorTests.cs:10-26).
Suggested fix: validate inputs (`totalReceivable > 0`, `0 <= downPayment <= totalReceivable`), floor
per-slice values (`Math.Floor` + remainder, like `InstallmentAmountCalculator`), and assert
`Σ slices == totalCommission && slices.All(s => s.Amount >= 0)` inside `Generate`.
Confidence: high (code), medium (reachability of the negative case).

**DA-22 | P3 | Tests / untested invariants | tests/Aqsat.UnitTests/Reports/PnlTotalsTests.cs , tests/Aqsat.UnitTests/Commission/CommissionGeneratorTests.cs**
Defect: two documented invariants are not asserted anywhere: `PnlTotals.MarketerCommissionPaid` must
be excluded from `TotalExpense` (PnlTotals.cs:19-21), and the commission guard must hold *with a
service fee in the denominator* / for a down-payment slice that includes a fee share.
Failure mode: someone moving `MarketerCommissionPaid` into `TotalExpense` "for completeness"
double-counts marketer commission in net profit and no test fails; and the service-fee case (where
`totalReceivable != netPremium`, the one case the generator's ratio maths is easy to get wrong) is
covered only at the endpoint level with a no-fee policy
(MarketerCommissionEndpointTests.cs:61 uses `ServiceFee: 0m`).
Evidence: `PnlTotalsTests` has three tests, none references `MarketerCommissionPaid`;
`CommissionGeneratorTests.Base_is_net_premium_never_total_receivable` (line 28-40) uses `ServiceFee
= 0` in effect (single installment, `downPayment: 0`) and never combines a fee with a down payment.
Suggested fix: add `Assert.Equal(..., totals.TotalExpense)` with a non-zero `MarketerCommissionPaid`,
and a generator test with `netPremium < totalReceivable`, `downPayment > 0` that asserts both the
rial guard and `Σ BasePortion == NetPremium`.
Confidence: high.

---

## Checked and found clean

- `src/Aqsat.Domain/Common/*` — `Entity`/`SoftDeletableEntity`/`AgencyOwnedEntity` give every
  operational entity `AgencyId`, `IsDeleted`/`DeletedAt`, `[Timestamp]`-style `RowVersion`; no
  operational entity I read hard-deletes, and none of the analysed entities omits `AgencyId` except
  the explicitly documented platform/1:1 tables (`Organization`, `OrgSettings`, `RiskSettings`,
  `ApiIrSettings`, `AgencyCreditBalance`, token indexes, `RecordLock/RecordPresence`, `AuditEntry`,
  `Monitoring/*`, `Update*`).
- `Customer` genuinely has no free-text notes field; `CollectionContact` is enums/dates/amounts only;
  national-ID plaintext + HMAC hash matches CLAUDE.md rule 12 (the stale "encrypted at rest" comment
  at Customer.cs:21-25 is documentation drift only).
- `Vehicle`/`Policy` subject optionality matches "multi-line from day one" (`VehicleId`,
  `PropertySubjectId` nullable, gated by `InsuranceLine.RequiresVehicle/RequiresProperty`).
- `Payment`/`PaymentAllocation` model rule 20 (payment own entity, many-to-many with installments)
  and rule 24's unique index shape.
- `CommissionEntry`/`AgencyCommissionEntry` rate locking (`RatePercent` copied, never recomputed from
  `MarketerRate`) and `EligibleAt`/`Status` fields.
- `CountdownUrgencyClassifier` buckets vs docs §3.3, including the open-window `daysRemaining <= 1`
  critical boundary; every call site I checked filters `Status != Settled`
  (CountdownController.cs:34, InstallmentsController.cs:85).
- `TodayMath` (Jalali month lengths/start-of-month, null-vs-zero goal semantics, non-negative goal
  remaining) and its tests; `PnlTotals` arithmetic/struct operator.
- `IranClock`/`PersianText`: fixed +3:30 offset (Iran abolished DST in 2022), Gregorian `DateOnly`
  storage, Persian-digit rendering.
- `NationalIdValidator` mod-11 checksum and 996/passport classification; `MobileNumberValidator`
  normalization; `PersonNameValidator` digit-only detection; `DigitNormalizer` Persian+Arabic ranges.
- `Permissions` — all 12 constants are actually enforced by `[Authorize(Policy = ...)]` somewhere
  (grep count per constant ≥ 1); no orphan permission.
- `PaymentAllocator` partial/overpayment/underpayment/credit-remainder logic and its 7 tests.
- `InstallmentAmountCalculator` floor + last-installment remainder for the normal case;
  `DownPaymentSuggester` clamp to non-negative.
- `PlateParser` car/motorcycle formats, Persian-digit and latin-transliteration paths (tested).
- Domain enums: every `byte` enum starts at 1 (so a defaulted/zero row is detectable), except
  `PolicyVerificationStage.FeePending = 0`, which is the intended initial stage; no enum value
  collisions found.
- `Auth`, `ApiIr` and `InputValidation` test areas examined (`AuthenticationTests`,
  `ScopeResolutionHierarchyTests`, `ApiIrClientTests`, `InputValidationEndpointTests`) — they exercise
  the behaviors their names claim (401/403/scope, sandbox routing, future/too-old PaidOn rejection).

## Needs Lead verification by building/tests

- DA-01/DA-04/DA-05 rely on configured values (agency separator, localized dates, contract spellings)
  that no test currently sets — reproduce with a `PolicyNumberFormat { Separator = "-" }` unit test
  and a Fanavaran fixture with «۱۴۰۴/۰۵/۰۱»; both are pure-function tests, no DB needed.
- DA-02's field-semantics change and DA-03's de-duplication touch persisted `BasePortion` values;
  confirm whether a backfill of existing `CommissionEntry.BasePortion` is required before changing the
  formula (existing rows are TotalReceivable-based).
- DA-06/DA-09 want schema or reporting changes; both need a migration review (no accidental Cascade,
  RLS policy coverage) and an owner decision.
- Split/`dotnet test` unavailable in this sandbox: the claims about tests passing/failing (DA-11,
  DA-20, DA-22) are static reads only — run `dotnet test --filter`
  Commission|Schedule|Import|Numbering to confirm the gaps before scheduling fixes.
- Outside my scope but adjacent to Application date rules (flag for the Infrastructure reviewer):
  `ImportService.cs:468` computes the Fanavaran `EndDate` with Gregorian `startDate.AddMonths(
  durationMonths)` instead of `DueDateCalculator.AddPersianMonths`, which can put the imported
  EndDate one day short of `StartDate + 12` Jalali months and then trip the schedule validation at
  PoliciesController.cs:1222. I did not verify this end-to-end.

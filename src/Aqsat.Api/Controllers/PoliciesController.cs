using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Commission;
using Aqsat.Application.Common;
using Aqsat.Application.Endorsements;
using Aqsat.Application.Numbering;
using Aqsat.Application.Schedule;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Numbering;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Risk;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Aqsat.Api.Controllers;

/// <summary>
/// docs/TASKS.md Task 6 (manual issuance) + Task 8 (schedule generation per §3.1/§3.2). The
/// "warning above MaxInstallments" and per-item failure isolation for the "batch grid where the
/// agent edits down payment and count for many policies at once" — the batch endpoint never lets
/// one bad row abort the rest, matching the same principle Task 6/7's import pipeline established.
/// </summary>
[ApiController]
[Route("api/policies")]
public sealed partial class PoliciesController(
    AppDbContext dbContext, IHolidayChecker holidayChecker, ICurrentUserContext currentUser,
    PolicyNumberSuggestionService numberSuggestionService,
    Aqsat.Infrastructure.Customers.CustomerCreationService customerCreationService,
    RiskIssuanceGateService issuanceGate,
    RiskAssessmentTrigger riskTrigger)
    : ControllerBase
{
    /// <summary>The marker ReportsController's cash-basis P&amp;L filters on to recognize a
    /// down-payment Payment (which carries no PaymentAllocation rows, since it isn't collected
    /// against any specific installment).</summary>
    public const string DownPaymentMethod = WellKnownPaymentMethods.DownPayment;

    /// <summary>Reason is mandatory on a correction (owner decision): the number is already printed
    /// on documents the customer holds, so "why it changed" must be answerable later.</summary>
    public sealed record UpdatePolicyNumberRequest(string PolicyNumber, string? Reason = null);

    /// <summary>Reason is mandatory on cancel and reopen for the same audit reason.</summary>
    public sealed record CancelPolicyRequest(string? Reason = null);

    /// <summary>Reason is mandatory. When the cancellation refunded money to the customer, the
    /// reopened policy must confirm the customer returned it: RefundReturnedOn is the receipt date
    /// of that returned money and RefundReturnReferenceNo is optional tracking.</summary>
    public sealed record ReopenPolicyRequest(
        string? Reason = null,
        DateOnly? RefundReturnedOn = null,
        string? RefundReturnReferenceNo = null);

    /// <summary>docs/POLICY-NUMBER.md §2/§3 — backs the issuance form's locked
    /// line/agency/year display and its serial suggestion.</summary>
    [HttpGet("number-suggestion")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<PolicyNumberSuggestionDto>> NumberSuggestion(
        [FromQuery] Guid insuranceLineId, [FromQuery] DateOnly issueDate, CancellationToken ct)
    {
        var suggestion = await numberSuggestionService.GetSuggestionAsync(
            currentUser.ActiveOrganizationId, insuranceLineId, issueDate, ct);

        return Ok(new PolicyNumberSuggestionDto(
            suggestion.InsurerName, suggestion.Separator, suggestion.LineCode,
            suggestion.LineCodes.Select(o => new PolicyNumberLineCodeDto(o.Code, o.Title, o.IsDefault)).ToList(),
            suggestion.AgencyCode,
            suggestion.YearDisplay, suggestion.SerialLength, suggestion.SuggestedSerial,
            suggestion.LastSerial, suggestion.LastIssueDate, suggestion.ComposedPreview, suggestion.CanCompose));
    }

    /// <summary>docs/TASK-24-POLICY-NUMBER.md §6 — non-blocking cross-checks for the "ورود دستی
    /// شمارهٔ کامل" escape hatch only (the structured form's segments can't disagree by
    /// construction). Always 200 — a mismatch is a warning to confirm, never an error.</summary>
    [HttpGet("number-warnings")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<PolicyNumberWarningsDto>> NumberWarnings(
        [FromQuery] string policyNumber, [FromQuery] Guid insuranceLineId, [FromQuery] DateOnly issueDate, CancellationToken ct)
    {
        var warnings = await numberSuggestionService.CheckWarningsAsync(
            currentUser.ActiveOrganizationId, policyNumber, insuranceLineId, issueDate, ct);
        return Ok(new PolicyNumberWarningsDto(warnings));
    }

    /// <summary>
    /// docs/TASKS.md Task 6 — manual issuance, fixed field order per docs/PHASE-1-SPEC.md §5. Only
    /// creates the Policy (+ Customer/Vehicle/PropertySubject as needed) — down payment and
    /// installment count are a separate step via the existing Schedule endpoint, not duplicated
    /// here. RequiresVehicle/RequiresProperty is enforced here, not just in the frontend
    /// (CLAUDE.md: "a service-layer rule keyed off InsuranceLine.RequiresVehicle").
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<CreatePolicyResultDto>> Create(CreatePolicyRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PolicyNumber))
        {
            return ValidationProblem("شمارهٔ بیمه‌نامه الزامی است.");
        }

        // docs/TASK-24-POLICY-NUMBER.md §4.4 — PolicyNumber is the source of truth and is "هرگز
        // بازنویسی نمی‌شود" (never rewritten); only trimmed, never separator-normalized. Normalize()
        // is applied separately below, only to derive the parsed Pn* search/report columns.
        var policyNumber = request.PolicyNumber.Trim();

        // docs/TASK-24-POLICY-NUMBER.md §6 — "تنها خطای مسدودکننده: شمارهٔ تکراری در همان
        // نمایندگی" — the unique index would also catch this, but only as a raw SQL exception with
        // no link to the existing policy for the agent to go look at. IgnoreQueryFilters is
        // deliberate: IX_Policies_AgencyId_PolicyNumber is NOT filtered, so a soft-deleted policy
        // keeps its number forever — checking only live rows let the insert hit the index and
        // surface as an unhandled 500 (production incident 2026-10-12, serial burned by an
        // abandoned wizard draft).
        var duplicate = await dbContext.Policies.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(p => p.AgencyId == currentUser.ActiveOrganizationId && p.PolicyNumber == policyNumber)
            .Select(p => new { p.Id, p.IsDeleted })
            .FirstOrDefaultAsync(ct);
        if (duplicate is not null)
        {
            return ValidationProblem(DuplicateNumberMessage(duplicate.Id, duplicate.IsDeleted));
        }

        var line = await dbContext.InsuranceLines.AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == request.InsuranceLineId && l.IsActive, ct);
        if (line is null)
        {
            return ValidationProblem("رشتهٔ بیمهٔ فعال یافت نشد.");
        }

        if (line.RequiresVehicle && IsEmptyVehicle(request.Vehicle))
        {
            return ValidationProblem("این رشتهٔ بیمه نیاز به مشخصات خودرو دارد.");
        }

        if (line.RequiresProperty && (request.Property is null || string.IsNullOrWhiteSpace(request.Property.Address)))
        {
            return ValidationProblem("این رشتهٔ بیمه نیاز به مشخصات ملک دارد.");
        }

        if (line.RequiresOccupation && request.Property?.OccupationId is null)
        {
            return ValidationProblem("این رشتهٔ بیمه نیاز به تعیین شغل بیمه‌شده دارد.");
        }

        if (request.NetPremium <= 0)
        {
            return ValidationProblem("حق بیمه باید مثبت باشد.");
        }

        var plateError = request.Vehicle is null ? null : VehiclePlateValidator.Validate(request.Vehicle);
        if (plateError is not null)
        {
            return ValidationProblem(plateError);
        }

        // TotalReceivable = NetPremium + ServiceFee feeds every installment/P&L calculation — a
        // negative or larger-than-premium fee is always a typo (field order mixup with the premium
        // box), and it corrupts the schedule silently if it lands.
        if (request.ServiceFee < 0 || request.ServiceFee > request.NetPremium)
        {
            return ValidationProblem("کارمزد خدمات نمی‌تواند منفی یا بیش از مبلغ حق بیمه باشد.");
        }

        // عوارض already lives inside the premium the agency was quoted, so it can never exceed
        // it — and it must never be negative, since TotalReceivable adds it straight through.
        // The marketer commission base is NetPremium alone, exactly so this money never carries
        // commission (Policy.Levies).
        if (request.Levies < 0 || request.Levies > request.NetPremium)
        {
            return ValidationProblem("عوارض نمی‌تواند منفی یا بیش از مبلغ حق بیمه باشد.");
        }

        if (request.AgencyCommissionPercent is { } commissionPct && (commissionPct < 0 || commissionPct > 100m))
        {
            return ValidationProblem("درصد کمیسیون نمایندگی باید بین ۰ تا ۱۰۰ باشد.");
        }

        if (request.MarketerId is { } requestedMarketerId
            && !await dbContext.Marketers.AsNoTracking().AnyAsync(m => m.Id == requestedMarketerId && m.IsActive, ct))
        {
            return ValidationProblem("بازاریاب فعال انتخاب‌شده یافت نشد.");
        }

        if (request.Property is { Value: < 0 })
        {
            return ValidationProblem("ارزش ملک نمی‌تواند منفی باشد.");
        }

        var manufactureYear = request.Vehicle is null
            ? null
            : VehicleManufactureYear.Normalize(request.Vehicle.ManufactureYear);
        if (request.Vehicle?.ManufactureYear is { } requestedManufactureYear
            && manufactureYear is null)
        {
            return ValidationProblem("سال ساخت خودرو معتبر نیست؛ سال شمسی یا میلادی وارد کنید.");
        }

        // A Jalali/Gregorian year mixup (1404 vs 2026) or a reversed month/day silently poisons
        // every due date the schedule generates from StartDate — this system's whole job is the
        // countdown those dates drive, so sanity-check the window instead of trusting the picker.
        var today = IranClock.Today();
        if (request.IssueDate < today.AddYears(-1) || request.IssueDate > today.AddYears(2))
        {
            return ValidationProblem("تاریخ صدور باید در بازهٔ یک سال گذشته تا دو سال آینده باشد.");
        }
        if (request.StartDate < request.IssueDate.AddMonths(-1) || request.StartDate > request.IssueDate.AddMonths(1))
        {
            return ValidationProblem("تاریخ شروع باید حداکثر یک ماه قبل یا بعد از تاریخ صدور باشد.");
        }
        // Manual policy coverage defaults to one full Jalali year from StartDate, but the frontend
        // may have shortened it (e.g., a 2-month policy). Accept the client's EndDate and validate
        // the bounds: minimum 1 Persian month, maximum 1 Persian year from StartDate.
        var minEndDate = DueDateCalculator.AddPersianMonths(request.StartDate, 1);
        var maxEndDate = DueDateCalculator.AddPersianMonths(request.StartDate, 12);
        if (request.EndDate < minEndDate || request.EndDate > maxEndDate)
        {
            return ValidationProblem($"تاریخ پایان باید بین {minEndDate:yyyy-MM-dd} و {maxEndDate:yyyy-MM-dd} باشد (حداقل ۱ ماه، حداکثر ۱ سال شمسی).");
        }

        if (request.EndDate <= request.StartDate)
        {
            return ValidationProblem("تاریخ پایان باید بعد از تاریخ شروع باشد.");
        }

        if (request.StartDate < today.AddYears(-1) || request.StartDate > today.AddYears(2))
        {
            return ValidationProblem(
                "تاریخ شروع باید در بازهٔ یک سال گذشته تا دو سال آینده باشد — در صورت تبدیل دستی تاریخ شمسی، سال را بازبینی کنید.");
        }

        var agencyId = currentUser.ActiveOrganizationId;

        // One transaction across the whole issuance: the vehicle/property/customer saves and the
        // policy save must land together or not at all — a failure after the vehicle save (most
        // commonly the duplicate-number race below) otherwise orphans rows RLS makes invisible to
        // every cleanup path.
        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);

        Guid customerId;
        if (request.CustomerId is { } existingCustomerId)
        {
            var exists = await dbContext.Customers.AsNoTracking().AnyAsync(c => c.Id == existingCustomerId, ct);
            if (!exists)
            {
                return ValidationProblem("بیمه‌گذار یافت نشد.");
            }

            customerId = existingCustomerId;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.CustomerFullName))
            {
                return ValidationProblem("نام بیمه‌گذار الزامی است.");
            }

            // The shared manual-creation path (extracted from here so the standalone "مشتری جدید"
            // form and the wizard register a customer through exactly the same rules).
            try
            {
                var customer = await customerCreationService.CreateAsync(
                    agencyId,
                    new Aqsat.Infrastructure.Customers.CreateCustomerInput(
                        request.CustomerFullName!, request.CustomerFirstName, request.CustomerLastName,
                        request.CustomerNationalId, request.CustomerMobile, request.CustomerEmergencyMobile,
                        request.CustomerPostalCode, request.CustomerAddress,
                        request.CustomerKind, request.CustomerPassportNumber, request.CustomerPassportExpiry,
                        request.CustomerGuarantorName, request.CustomerGuarantorMobile),
                    ct);
                customerId = customer.Id;
            }
            catch (Aqsat.Infrastructure.Customers.CustomerCreationException ex)
            {
                return ValidationProblem(ex.Message);
            }
        }

        // Risk issuance gate — read the agency's IssuanceGateMode + the customer's latest
        // RiskAssessment.Decision. HardBlock+Decline or SoftBlock+Decline refuses issuance.
        // A customer with no assessment on file is never blocked (nothing to decide on).
        var gate = await issuanceGate.EvaluateAsync(customerId, agencyId, ct);
        if (gate.IsBlocked)
        {
            return ValidationProblem(gate.Reason);
        }

        Guid? vehicleId = null;
        if (!IsEmptyVehicle(request.Vehicle))
        {
            var v = request.Vehicle!;
            var isMotorcycle = VehiclePlateValidator.IsMotorcycle(v.PlateType);
            // docs/TASK-25-IDENTITY-VEHICLE.md §5.2 — motorcycle plates reuse TwoDigit (first 3)
            // + ThreeDigit (last 5), have no Letter or IranCode, so structured completeness
            // only requires those two fields.
            var hasStructuredPlate = isMotorcycle
                ? !string.IsNullOrWhiteSpace(v.PlateTwoDigit) && !string.IsNullOrWhiteSpace(v.PlateThreeDigit)
                : !string.IsNullOrWhiteSpace(v.PlateTwoDigit) && !string.IsNullOrWhiteSpace(v.PlateLetter)
                    && !string.IsNullOrWhiteSpace(v.PlateThreeDigit) && !string.IsNullOrWhiteSpace(v.PlateIranCode);

            var vehicle = new Vehicle
            {
                AgencyId = agencyId,
                // docs/TASK-25-IDENTITY-VEHICLE.md §5.3 — PlateNormalized is always derived
                // server-side from the structured parts, never trusted as a client-sent string.
                Plate = hasStructuredPlate
                    ? isMotorcycle
                        ? PlateParser.ComposeMotorcycle(v.PlateTwoDigit!, v.PlateThreeDigit!)
                        : PlateParser.Compose(v.PlateTwoDigit!, v.PlateLetter!, v.PlateThreeDigit!, v.PlateIranCode!)
                    : v.Plate,
                Vin = v.Vin,
                Chassis = v.Chassis,
                Make = v.Make,
                Model = v.Model,
                Year = v.Year,
                PlateType = v.PlateType is { } pt ? (PlateType)pt : PlateType.Personal,
                PlateTwoDigit = hasStructuredPlate ? DigitNormalizer.ToLatin(v.PlateTwoDigit!) : null,
                PlateLetter = hasStructuredPlate && !isMotorcycle ? v.PlateLetter : null,
                PlateThreeDigit = hasStructuredPlate ? DigitNormalizer.ToLatin(v.PlateThreeDigit!) : null,
                PlateIranCode = hasStructuredPlate && !isMotorcycle ? DigitNormalizer.ToLatin(v.PlateIranCode!) : null,
                EngineNumber = string.IsNullOrWhiteSpace(v.EngineNumber) ? null : v.EngineNumber.Trim(),
                VehicleType = string.IsNullOrWhiteSpace(v.VehicleType) ? null : v.VehicleType.Trim(),
                ManufactureYear = manufactureYear,
            };
            vehicle.PlateNormalized = hasStructuredPlate ? vehicle.Plate : null;
            dbContext.Vehicles.Add(vehicle);
            await dbContext.SaveChangesAsync(ct);
            vehicleId = vehicle.Id;
        }

        Guid? propertySubjectId = null;
        if (request.Property is not null && !string.IsNullOrWhiteSpace(request.Property.Address))
        {
            var property = new PropertySubject
            {
                AgencyId = agencyId,
                Address = request.Property.Address.Trim(),
                PostalCode = request.Property.PostalCode,
                Type = request.Property.Type,
                Value = request.Property.Value,
                OccupationId = request.Property.OccupationId,
            };
            dbContext.PropertySubjects.Add(property);
            await dbContext.SaveChangesAsync(ct);
            propertySubjectId = property.Id;
        }

        // The marketer's rate is locked at issuance (docs/PHASE-1-SPEC.md §2.2/§3.5) — a later rate
        // change must never alter this policy. If no rate is configured yet for this marketer/line
        // (Task 13 is not built in this pass), the policy is still created; commission generation is
        // simply deferred until a rate exists.
        decimal? marketerRatePercent = null;
        if (request.MarketerId is { } marketerId)
        {
            marketerRatePercent = await dbContext.MarketerRates
                .AsNoTracking()
                .Where(r => r.MarketerId == marketerId && r.InsuranceLineId == request.InsuranceLineId
                    && r.EffectiveFrom <= request.IssueDate && (r.EffectiveTo == null || r.EffectiveTo >= request.IssueDate))
                .OrderByDescending(r => r.EffectiveFrom)
                .Select(r => (decimal?)r.RatePercent)
                .FirstOrDefaultAsync(ct);
        }

        // The agency's own commission rate from the insurer is locked at issuance the same way —
        // an explicit AgencyCommissionPercent on the request always wins (manual override /
        // PUT-style backfill from before this rate table existed); otherwise auto-lookup the
        // active per-line rate, same precedence as the marketer lookup above.
        var agencyCommissionPercent = request.AgencyCommissionPercent
            ?? await dbContext.AgencyCommissionRates
                .AsNoTracking()
                .Where(r => r.InsuranceLineId == request.InsuranceLineId
                    && r.EffectiveFrom <= request.IssueDate && (r.EffectiveTo == null || r.EffectiveTo >= request.IssueDate))
                .OrderByDescending(r => r.EffectiveFrom)
                .Select(r => (decimal?)r.RatePercent)
                .FirstOrDefaultAsync(ct);

        // مالیات بر ارزش افزوده on the agency's own fee — the dated rate effective on the ISSUE
        // date, never a hardcoded percentage (VatRate explains why: 9% before 1400, 10% since, and
        // the budget law can change it). No rate configured → zero, and this issuance is unchanged.
        // The amount is locked into Policy.VatAmount here so a later rate change cannot rewrite it.
        var vatRatePercent = await dbContext.VatRates
            .AsNoTracking()
            .Where(r => r.EffectiveFrom <= request.IssueDate && (r.EffectiveTo == null || r.EffectiveTo >= request.IssueDate))
            .OrderByDescending(r => r.EffectiveFrom)
            .Select(r => (decimal?)r.RatePercent)
            .FirstOrDefaultAsync(ct);

        // docs/TASK-24-POLICY-NUMBER.md §5 — parsing never blocks issuance; a failed parse just
        // leaves PnIsParsed=false with a note while PolicyNumber itself is still saved verbatim.
        // Ensures the format/line-code defaults exist even if this agency's very first action is
        // issuing a policy without ever hitting the number-suggestion endpoint first.
        await PolicyNumberDefaultsSeeder.EnsureAgencyDefaultsAsync(dbContext, agencyId, ct);
        var format = await dbContext.PolicyNumberFormats.AsNoTracking().FirstOrDefaultAsync(f => f.IsActive, ct);
        var parts = format is not null
            ? PolicyNumberParser.Parse(policyNumber, format)
            : new PolicyNumberParts(policyNumber, null, null, null, null, false, "الگوی شماره‌ای برای این نمایندگی تنظیم نشده است.");

        // Missing keeps the historical installment interpretation for older API clients, but every
        // installment mode — explicit or implicit — arms the hard verification gate. Unknown values
        // are rejected rather than becoming a fourth, bypass-capable mode.
        var paymentType = request.PaymentType?.Trim();
        if (!string.IsNullOrWhiteSpace(paymentType)
            && !string.Equals(paymentType, "cash", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(paymentType, "installment", StringComparison.OrdinalIgnoreCase))
        {
            return ValidationProblem("نوع پرداخت نامعتبر است؛ فقط cash یا installment مجاز است.");
        }
        var isInstallment = !string.Equals(paymentType, "cash", StringComparison.OrdinalIgnoreCase);
        // The platform owner can switch the issuance-verification chain (step 4) off entirely
        // (PlatformPaymentSettings.VerificationEnabled) while the PSP license is pending: an
        // installment policy then stamps RequiresVerification=false at creation and issues like cash
        // — schedule plus manual receipt, no portal chain, no inquiry fee, no gateway. Absent row =
        // enabled (the current behavior), so a fresh install never boots with the chain silently off.
        var verificationEnabled = await dbContext.PlatformPaymentSettings
            .AsNoTracking()
            .Select(s => (bool?)s.VerificationEnabled)
            .FirstOrDefaultAsync(ct) ?? true;

        // Owner-set per-agency verification boundary (owner decision 2026-10-13). An installment
        // policy is HISTORICAL — skips verification and consumes no credit — only when BOTH its
        // IssueDate and StartDate predate the boundary (AND, not OR: a policy that starts on/after
        // the boundary is new even if it was dated earlier). This lets an agency backfill policies
        // it issued before onboarding (نمایندگی فراهانی's 940 pre-onboarding policies) without
        // paying for verification already done, while every policy dated on/after the boundary runs
        // the full chain. Null boundary = unset = nothing is historical (pre-1.7.0 behavior), so a
        // fresh agency never silently skips verification.
        var verificationStartDate = await dbContext.OrgSettings.AsNoTracking()
            .Where(s => s.OrganizationId == agencyId)
            .Select(s => (DateOnly?)s.VerificationStartDate)
            .FirstOrDefaultAsync(ct);
        var isHistorical = verificationStartDate is { } vsd
            && request.IssueDate < vsd
            && request.StartDate < vsd;

        var requiresVerification = isInstallment && verificationEnabled && !isHistorical;

        // Multi-insurer agencies issue through more than one insurer; the per-insurer remittance
        // liability view groups on this. Unspecified → the agency's own insurer (Organization.
        // InsurerName), which is also what every existing policy predating this column resolves to.
        var insurerName = string.IsNullOrWhiteSpace(request.InsurerName)
            ? await dbContext.Organizations.AsNoTracking()
                .Where(o => o.Id == agencyId).Select(o => o.InsurerName).FirstOrDefaultAsync(ct)
            : request.InsurerName.Trim();

        var policy = new Policy
        {
            AgencyId = agencyId,
            PolicyNumber = policyNumber,
            InsuranceLineId = request.InsuranceLineId,
            CustomerId = customerId,
            VehicleId = vehicleId,
            PropertySubjectId = propertySubjectId,
            // Manually issued policies have no Fanavaran-style contract name to match against a
            // template — IsInstallment is the agent's own نقدی/اقساطی choice at step 3.
            ContractName = "صدور دستی",
            IsInstallment = isInstallment,
            RequiresVerification = requiresVerification,
            // Two mutually-exclusive audit markers for the two reasons an installment policy can skip
            // verification while the chain is ON: the owner switched the whole chain off
            // (VerificationBypassedByOwner), or this policy predates the agency's owner-set boundary
            // (VerificationSkippedHistorical). Cash/imported and chain-on new policies set neither.
            VerificationBypassedByOwner = isInstallment && !verificationEnabled,
            VerificationSkippedHistorical = isInstallment && verificationEnabled && isHistorical,
            // Manual rows begin in the existing pending-confirmation state. They do not count as
            // active/earned policies until the wizard's server-side finalize endpoint accepts the
            // required schedule/verification/payment evidence.
            Status = PolicyStatus.PendingConfirmation,
            IssueDate = request.IssueDate,
            StartDate = request.StartDate,
            EndDate = request.EndDate,
            NetPremium = request.NetPremium,
            ServiceFee = request.ServiceFee,
            Levies = request.Levies,
            VatAmount = VatCalculator.Amount(request.ServiceFee, vatRatePercent),
            DownPayment = 0,
            InstallmentCount = 0,
            MarketerId = request.MarketerId,
            MarketerRatePercent = marketerRatePercent,
            PreviousInsurer = request.PreviousInsurer,
            IsRenewal = request.IsRenewal,
            InsurerName = insurerName,
            AgencyCommissionPercent = agencyCommissionPercent,
            AgencyCommissionAmount = agencyCommissionPercent is { } pct ? request.NetPremium * pct / 100m : null,
            PnLineCode = parts.LineCode,
            PnAgencyCode = parts.AgencyCode,
            PnYear = parts.Year,
            PnSerial = parts.Serial,
            PnIsParsed = parts.IsParsed,
            PnParseNote = parts.Note,
            PnManualEntry = request.PnManualEntry,
        };
        dbContext.Policies.Add(policy);
        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The duplicate pre-check above raced another tab issuing the same number — the unique
            // index caught it at the database. Disposing the transaction rolls the vehicle/property
            // rows back too; re-check so the agent gets the same linked message as the slow path.
            // IgnoreQueryFilters for the same reason as the pre-check: the unfiltered index counts
            // soft-deleted rows, so the conflicting row may be one the filtered read cannot see.
            var racedDuplicate = await dbContext.Policies.AsNoTracking()
                .IgnoreQueryFilters()
                .Where(p => p.AgencyId == currentUser.ActiveOrganizationId && p.PolicyNumber == policyNumber)
                .Select(p => new { p.Id, p.IsDeleted })
                .FirstOrDefaultAsync(ct);
            if (racedDuplicate is not null)
            {
                return ValidationProblem(DuplicateNumberMessage(racedDuplicate.Id, racedDuplicate.IsDeleted));
            }

            throw;
        }

        // Atomic issuance (owner decision 2026-12-13). The wizard confirms a schedule PREVIEW and
        // this call lands the policy, its installments and both commission ledgers in the SAME
        // transaction. Nothing exists server-side before that click, so steps 1 and 2 stay freely
        // revisitable — before this, the policy row was born at the step-2 transition and going back
        // left an orphan behind. Omitting InstallmentCount keeps the old two-step path.
        ScheduleResultDto? schedule = null;
        if (request.InstallmentCount is { } scheduledCount)
        {
            if (!isInstallment)
            {
                return ValidationProblem("بیمه‌نامهٔ نقدی اقساط ندارد.");
            }

            var (plan, scheduleError) = await PlanScheduleAsync(
                agencyId, policy.TotalReceivable, policy.StartDate, policy.EndDate,
                request.DownPayment ?? 0, scheduledCount, ct);
            if (scheduleError is not null)
            {
                return ValidationProblem(scheduleError);
            }

            schedule = await ApplyScheduleAsync(policy, plan!, request.DownPayment ?? 0, request.DownPaymentDueDate, ct);
        }

        await tx.CommitAsync(ct);

        return Ok(new CreatePolicyResultDto(policy.Id, policy.PolicyNumber, customerId, schedule));
    }

    /// <summary>A live duplicate links to the policy so the agent can inspect it; a soft-deleted
    /// one has no page to link to (every detail view hides deleted rows), so the message says so
    /// instead of offering a link that would 404.</summary>
    private static string DuplicateNumberMessage(Guid existingId, bool existingDeleted) =>
        existingDeleted
            ? "این شماره قبلاً استفاده شده و بیمه‌نامهٔ مرتبط حذف شده است؛ شمارهٔ دیگری انتخاب کنید."
            : $"این شماره قبلاً برای بیمه‌نامهٔ دیگری ثبت شده است: {existingId}";

    /// <summary>Server-side completion of the wizard. A policy becomes Active only when its schedule,
    /// verification and required receipt evidence all exist; the frontend button is never the guard.</summary>
    [HttpPost("{id:guid}/finalize")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult> Finalize(Guid id, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null) return NotFound();
        if (policy.Status == PolicyStatus.Active) return NoContent();
        if (policy.Status != PolicyStatus.PendingConfirmation)
            return ValidationProblem("فقط بیمه‌نامهٔ در انتظار تأیید قابل نهایی‌سازی است.");

        var readinessError = await FinalizationReadinessErrorAsync(policy, ct);
        if (readinessError is not null) return ValidationProblem(readinessError);

        // Risk issuance gate at finalize — refuse activation if the customer's latest risk
        // decision is Decline and the agency gate is HardBlock or SoftBlock.
        var finalizeGate = await issuanceGate.EvaluateAsync(policy.CustomerId, policy.AgencyId, ct);
        if (finalizeGate.IsBlocked)
        {
            return ValidationProblem(finalizeGate.Reason);
        }

        policy.Status = PolicyStatus.Active;
        await dbContext.SaveChangesAsync(ct);

        // New active policy (cash or installment): refresh the risk snapshot now; the monthly
        // scheduled run picks up only open-installment customers afterwards.
        await riskTrigger.TryAssessAsync(
            policy.CustomerId, currentUser.UserId, currentUser.DisplayName, "نهایی‌سازی بیمه‌نامه", ct);

        return NoContent();
    }

    private async Task<string?> FinalizationReadinessErrorAsync(Policy policy, CancellationToken ct)
    {
        if (!policy.IsInstallment)
        {
            var paid = await dbContext.Payments.AsNoTracking().AnyAsync(p =>
                p.InstallmentIdHint == policy.Id && p.Method != DownPaymentMethod
                && p.Amount == policy.TotalReceivable && !p.IsDeleted, ct);
            return paid ? null : "ابتدا پرداخت کامل مبلغ بیمه‌نامه ثبت شود.";
        }

        if (policy.InstallmentCount <= 0) return "ابتدا اقساط بیمه‌نامه زمان‌بندی شود.";
        if (await VerificationGateActiveAsync(policy, ct))
        {
            var approved = await dbContext.CustomerPortalInvitations.AsNoTracking().AnyAsync(i =>
                i.PolicyId == policy.Id && !i.IsDeleted
                && (i.Stage == PolicyVerificationStage.CustomerApproved || i.Stage == PolicyVerificationStage.Completed), ct);
            if (!approved) return "ابتدا اعتبارسنجی و تأیید قرارداد مشتری تکمیل شود.";
        }
        if (policy.DownPaymentDueDate is not null) return null; // deferred collection — no DP required at finalize
        if (policy.DownPayment <= 0) return null;

        var received = await dbContext.Payments.AsNoTracking().AnyAsync(p =>
            p.InstallmentIdHint == policy.Id && p.Method == DownPaymentMethod
            && p.Amount == policy.DownPayment && !p.IsDeleted, ct);
        return received ? null : "ابتدا پیش‌پرداخت تعریف‌شده دریافت شود.";
    }

    /// <summary>Whether the verification gate actually applies to this policy. The owner's LIVE
    /// VerificationEnabled switch wins over the creation-time RequiresVerification stamp (owner
    /// decision 2026-10-06, incident follow-up): flipping the switch off must release the
    /// down-payment and finalize gates for policies that were born under the switch and are stuck
    /// mid-chain — otherwise "verification off" only helps future issuances and leaves half-stuck
    /// rows unfinishable without the customer's contract approval. Absent settings row = enabled
    /// (the safe default, same rule as every other reader of this switch). The table has no
    /// AgencyId, so this read is RLS-free regardless of the ambient scope.</summary>
    private async Task<bool> VerificationGateActiveAsync(Policy policy, CancellationToken ct)
    {
        if (!policy.RequiresVerification) return false;
        var verificationEnabled = await dbContext.PlatformPaymentSettings
            .AsNoTracking()
            .Select(s => (bool?)s.VerificationEnabled)
            .FirstOrDefaultAsync(ct);
        return verificationEnabled ?? true;
    }

    /// <summary>در انتظار تأیید مشتری — the agent flags a freshly-issued policy as awaiting the
    /// customer's sign-off. Purely an internal worklist marker; nothing customer-facing changes.</summary>
    [HttpPut("{id:guid}/mark-pending-confirmation")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult> MarkPendingConfirmation(Guid id, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.Status != PolicyStatus.Active)
        {
            return ValidationProblem("فقط بیمه‌نامهٔ فعال قابل انتقال به «در انتظار تأیید» است.");
        }

        policy.Status = PolicyStatus.PendingConfirmation;
        await dbContext.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>The customer confirmed — back to Active.</summary>
    [HttpPut("{id:guid}/confirm")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult> Confirm(Guid id, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.Status != PolicyStatus.PendingConfirmation)
        {
            return ValidationProblem("این بیمه‌نامه در وضعیت «در انتظار تأیید» نیست.");
        }

        var readinessError = await FinalizationReadinessErrorAsync(policy, ct);
        if (readinessError is not null)
        {
            return ValidationProblem(readinessError);
        }

        policy.Status = PolicyStatus.Active;
        await dbContext.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Backfills the insurer's commission rate for a policy issued before it was known —
    /// docs/TASKS.md Task 15's P&amp;L income line depends on this being set.</summary>
    [HttpPut("{id:guid}/agency-commission")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult> SetAgencyCommission(Guid id, [FromBody] decimal agencyCommissionPercent, CancellationToken ct)
    {
        if (agencyCommissionPercent <= 0)
        {
            return ValidationProblem("درصد کارمزد باید مثبت باشد.");
        }

        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        policy.AgencyCommissionPercent = agencyCommissionPercent;
        policy.AgencyCommissionAmount = policy.NetPremium * agencyCommissionPercent / 100m;
        await dbContext.SaveChangesAsync(ct);

        return NoContent();
    }

    /// <summary>
    /// <summary>
    /// Corrects the policy number. It used to be allowed only while status != Active, which made it
    /// unreachable: issuance is exactly the moment a policy becomes Active. A correction after
    /// documents were printed is allowed (owner request) but never silent: the reason is mandatory
    /// and rides into the audit row, and the derived Pn* search/report columns are re-parsed so they
    /// stop describing the old number. PolicyNumber itself is stored verbatim
    /// (docs/TASK-24-POLICY-NUMBER.md §4.4 — it is never separator-normalized).
    /// The duplicate check ignores the soft-delete filter: IX_Policies_AgencyId_PolicyNumber is not
    /// filtered, so a deleted policy keeps its number and would otherwise surface as a raw 500 — the
    /// same production incident the issuance path guards against (2026-10-12).
    /// </summary>
    [HttpPut("{id:guid}/number")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult> UpdatePolicyNumber(Guid id, [FromBody] UpdatePolicyNumberRequest request, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ValidationProblem("ثبت دلیل اصلاح شماره بیمه‌نامه الزامی است.");
        }

        // The audit description column is nvarchar(400) and the reason shares it with the number;
        // cap it here instead of letting a pasted paragraph fail the save.
        if (reason.Length > 200)
        {
            reason = reason[..200];
        }

        var trimmed = request.PolicyNumber.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return ValidationProblem("شماره بیمه‌نامه نمی‌تواند خالی باشد.");
        }

        var duplicate = await dbContext.Policies.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(p => p.AgencyId == policy.AgencyId && p.Id != id && p.PolicyNumber == trimmed)
            .Select(p => new { p.Id, p.IsDeleted })
            .FirstOrDefaultAsync(ct);
        if (duplicate is not null)
        {
            return ValidationProblem(DuplicateNumberMessage(duplicate.Id, duplicate.IsDeleted));
        }

        if (policy.PolicyNumber.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return NoContent(); // no-op, already correct — nothing to re-parse or audit
        }

        await PolicyNumberDefaultsSeeder.EnsureAgencyDefaultsAsync(dbContext, policy.AgencyId, ct);
        var format = await dbContext.PolicyNumberFormats.AsNoTracking().FirstOrDefaultAsync(f => f.IsActive, ct);
        var parts = format is not null
            ? PolicyNumberParser.Parse(trimmed, format)
            : new PolicyNumberParts(trimmed, null, null, null, null, false, "فرمت شماره بیمه‌نامه برای این سازمان تعریف نشده است.");

        policy.PolicyNumber = trimmed;
        policy.PnLineCode = parts.LineCode;
        policy.PnAgencyCode = parts.AgencyCode;
        policy.PnYear = parts.Year;
        policy.PnSerial = parts.Serial;
        policy.PnIsParsed = parts.IsParsed;
        policy.PnParseNote = parts.Note;

        // Only for the audit description of THIS save; NotMapped, so never persisted.
        policy.CorrectionReason = reason;

        await dbContext.SaveChangesAsync(ct);
        policy.CorrectionReason = null;

        return NoContent();
    }

    /// <summary>
    /// Cancels a policy. Allowed only when NO payment of any kind has been received against it —
    /// down payment and full payment carry InstallmentIdHint = policy.Id, installment payments
    /// carry the installment's Id, so the guard unions both. A policy whose installments are all
    /// unsettled/unpaid can be cancelled; its open installments simply stay as historical rows of
    /// a cancelled policy (the established Cancelled-status contract: countdown, Today, reminders,
    /// worklists and the DP report all exclude Status == Cancelled). The policy itself stays
    /// visible in its file with the «باطل‌شده» badge — soft status, never a hard delete (rule 7).
    ///
    /// Cancel is reversible through /reopen (owner decision 2026-12-08): the reason, the moment
    /// and the status to restore are persisted, and pending commission slices are forfeited so the
    /// marketer panel never shows money waiting on a cancelled policy. Verification rejection also
    /// sets Cancelled but leaves those columns null, which keeps it terminal.
    /// </summary>
    /// <summary>What the cancellation form shows before the operator confirms: whether a direct
    /// cancel is allowed (no payment on file) and the debt the customer will owe — the elapsed
    /// coverage share minus what was actually collected. Uses the same calculator as the cancel
    /// itself so the preview can never disagree with the stored receivable.</summary>
    [HttpGet("{id:guid}/cancel-preview")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<CancelPreviewDto>> CancelPreview(Guid id, CancellationToken ct)
    {
        var policy = await dbContext.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        var today = IranClock.Today();
        var collected = await PolicyCollectedAsync(id, ct);
        var (_, elapsedMonths, totalMonths, elapsedPremium) = CancellationRefundCalculator.Suggest(
            policy.TotalReceivable, collected, policy.StartDate, policy.EndDate, today);
        var debt = CancellationDebtCalculator.Debt(elapsedPremium, collected);
        var blocker = policy.Status == PolicyStatus.Cancelled
            ? "این بیمه‌نامه قبلاً ابطال شده است."
            : await CancellationBlockerAsync(id, ct);

        return Ok(new CancelPreviewDto(
            blocker is null, blocker, collected, elapsedMonths, totalMonths, elapsedPremium, debt));
    }

    [HttpPut("{id:guid}/cancel")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult> Cancel(Guid id, [FromBody] CancelPolicyRequest request, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.Status == PolicyStatus.Cancelled)
        {
            return ValidationProblem("این بیمه‌نامه قبلاً لغو شده است.");
        }

        var reason = NormalizeStatusReason(request.Reason);
        if (reason is null)
        {
            return ValidationProblem("ثبت دلیل ابطال بیمه‌نامه الزامی است.");
        }

        var blocker = await CancellationBlockerAsync(id, ct);
        if (blocker is not null)
        {
            return ValidationProblem(
                $"{blocker} و قابل لغو نیست. برای ابطال باید از مسیر اصلاحیهٔ بیمه استفاده شود.");
        }

        policy.StatusBeforeCancellation = policy.Status;
        policy.Status = PolicyStatus.Cancelled;
        policy.CancelledAt = DateTimeOffset.UtcNow;
        policy.CancellationReason = reason;
        policy.StatusChangeAction = "cancel";
        policy.StatusChangeReason = reason;

        await ForfeitPendingCommissionsAsync(id, ct);

        // Direct cancel is only allowed with no payment on file, so collected is zero.
        AddCancellationReceivable(policy, IranClock.Today());

        await dbContext.SaveChangesAsync(ct);
        policy.StatusChangeAction = null;
        policy.StatusChangeReason = null;

        return NoContent();
    }

    /// <summary>
    /// Reverses an operator cancellation. Terminal paths are refused: a policy the credit chain
    /// rejected has no CancellationReason, so it cannot be reopened into Active and bypass
    /// verification. Two paths are reversible:
    /// - direct cancel: still guarded by <see cref="CancellationBlockerAsync"/> (no payments on file);
    /// - CancelPolicy endorsement: the refunded money must be confirmed returned by the customer
    ///   (a positive counter-payment), open installments get their pre-cancellation amount back,
    ///   and unpaid commission slices forfeited at cancel are restored to the status their
    ///   installment's money deserves. Paid slices are never touched. Any receipt against the
    ///   customer receivable still blocks the reopen.
    /// </summary>
    [HttpPut("{id:guid}/reopen")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult> Reopen(Guid id, [FromBody] ReopenPolicyRequest request, CancellationToken ct)
    {
        // Serialize the status flip with the payment/endorsement checks so two operators cannot
        // both reopen and reverse the same refund, or race a cancel.
        await using var tx = await dbContext.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);

        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.Status != PolicyStatus.Cancelled)
        {
            return ValidationProblem("فقط بیمه‌نامهٔ باطل‌شده قابل برگشت است.");
        }

        if (policy.CancellationReason is null || policy.StatusBeforeCancellation is null)
        {
            return ValidationProblem(
                "این بیمه‌نامه از مسیر رد اعتبارسنجی باطل شده و قابل برگشت نیست؛ برای صدور مجدد از ویزارد استفاده کنید.");
        }

        var reason = NormalizeStatusReason(request.Reason);
        if (reason is null)
        {
            return ValidationProblem("ثبت دلیل برگشت از ابطال الزامی است.");
        }

        // Rule 22's spirit reversed: money already received against the claim belongs to the
        // agency. Reopening the policy must never silently cancel collected debt, so once any
        // receipt has touched a receivable of this policy, the cancellation cannot be undone.
        var receivedReceivables = await dbContext.CustomerReceivables
            .AnyAsync(r => r.PolicyId == id && r.PaidAmount > 0m, ct);
        if (receivedReceivables)
        {
            return ValidationProblem("بیمه‌نامه دارای مطالبهٔ وصول‌شده است؛ برگشت از ابطال ممکن نیست.");
        }

        // The cancellation document that put this policy here, if the operator used the
        // endorsement path. Null means the direct cancel path (no payments on file).
        var cancelEndorsement = await dbContext.Endorsements
            .Where(e => e.PolicyId == id
                && e.Type == EndorsementTypes.CancelPolicy && e.ReversedAt == null)
            .OrderByDescending(e => e.IssueDate)
            .FirstOrDefaultAsync(ct);

        var installments = await dbContext.Installments
            .Where(i => i.PolicyId == id)
            .OrderBy(i => i.SeqNo)
            .ToListAsync(ct);

        var now = DateTimeOffset.UtcNow;
        if (cancelEndorsement is null)
        {
            var blocker = await CancellationBlockerAsync(id, ct);
            if (blocker is not null)
            {
                return ValidationProblem($"{blocker} و قابل برگشت نیست.");
            }
        }
        else
        {
            // A cancellation saved before the snapshot column existed closed open installments at
            // PaidAmount and kept no original amount. Reopening it would leave a shrunken schedule
            // behind an Active policy, so refuse instead of silently corrupting the money.
            if (installments.Count > 0 && installments.All(i => i.PreCancellationAmount is null))
            {
                return ValidationProblem(
                    "این ابطال پیش از افزودن قابلیت برگشت از ابطال ثبت شده و مبلغ اصلی اقساط آن نگه داشته نشده است؛ برگشت ممکن نیست.");
            }

            var refundError = await ReverseCancellationRefundAsync(
                policy, cancelEndorsement, request, now, ct);
            if (refundError is not null)
            {
                return ValidationProblem(refundError);
            }
        }

        // Undo the cancellation's close-at-paid-amount step: every installment that carried a
        // snapshot gets its original amount back, and its status follows the money actually paid.
        foreach (var installment in installments.Where(i => i.PreCancellationAmount is not null))
        {
            var originalAmount = installment.PreCancellationAmount!.Value;
            installment.Amount = originalAmount;
            installment.PreCancellationAmount = null;
            installment.Status = installment.PaidAmount <= 0m
                ? InstallmentStatus.Unpaid
                : installment.PaidAmount >= originalAmount
                    ? InstallmentStatus.Settled
                    : InstallmentStatus.Partial;
        }

        var target = policy.StatusBeforeCancellation.Value;
        policy.Status = target == PolicyStatus.Cancelled ? PolicyStatus.Active : target;
        policy.StatusChangeAction = "reopen";
        policy.StatusChangeReason = reason;

        await RestoreForfeitedCommissionsAsync(policy, installments, now, ct);

        if (cancelEndorsement is not null)
        {
            cancelEndorsement.ReversedAt = now;
        }

        // Reopening undoes the cancellation and its debt claim; a later cancel creates it again.
        var openReceivables = await dbContext.CustomerReceivables
            .Where(r => r.PolicyId == id && r.Status == CustomerReceivableStatus.Open)
            .ToListAsync(ct);
        foreach (var receivable in openReceivables)
        {
            receivable.Status = CustomerReceivableStatus.Cancelled;
        }

        await dbContext.SaveChangesAsync(ct);
        policy.StatusChangeAction = null;
        policy.StatusChangeReason = null;

        await tx.CommitAsync(ct);

        return NoContent();
    }

    /// <summary>
    /// The refund money left the agency when the policy was cancelled; reopening is only valid
    /// once the customer has returned it. Records a positive counter-payment in the same fund and
    /// links it to the reversed cancellation endorsement, so the cash history stays truthful and
    /// the collected-money sums can exclude it by its well-known Method label.
    /// </summary>
    private async Task<string?> ReverseCancellationRefundAsync(
        Policy policy, Endorsement cancelEndorsement, ReopenPolicyRequest request,
        DateTimeOffset now, CancellationToken ct)
    {
        var refundAmount = cancelEndorsement.RefundAmount ?? 0m;
        if (refundAmount <= 0m)
        {
            // No cash moved at cancellation, so there is nothing to take back.
            return null;
        }

        var refundPayments = await dbContext.Payments
            .Where(p => p.EndorsementId == cancelEndorsement.Id
                && p.Method == WellKnownPaymentMethods.CancellationRefund && !p.IsDeleted)
            .ToListAsync(ct);
        if (refundPayments.Count != 1 || refundPayments[0].Amount != -refundAmount)
        {
            return "پرداخت برگشتی این ابطال یافت نشد یا مبلغ آن با سند ابطال نمی‌خواند؛ برگشت از ابطال ممکن نیست.";
        }

        if (request.RefundReturnedOn is not { } returnedOn)
        {
            return "تاریخ دریافت مبلغ برگشتی از مشتری را وارد کنید.";
        }

        if (!PaymentDateValidator.IsValid(returnedOn))
        {
            return PaymentDateValidator.ErrorMessage;
        }

        var refundPayment = refundPayments[0];
        if (returnedOn < refundPayment.PaidOn)
        {
            return "تاریخ دریافت مبلغ برگشتی نمی‌تواند پیش از تاریخ پرداخت برگشتی باشد.";
        }

        if (request.RefundReturnReferenceNo is { Length: > 60 })
        {
            return "شمارهٔ مرجع دریافت برگشتی باید حداکثر ۶۰ کاراکتر باشد.";
        }

        var reversal = new Payment
        {
            AgencyId = policy.AgencyId,
            CustomerId = policy.CustomerId,
            InstallmentIdHint = policy.Id,
            EndorsementId = cancelEndorsement.Id,
            ClientRequestId = Guid.NewGuid(),
            Amount = refundAmount,
            PaidOn = returnedOn,
            Method = WellKnownPaymentMethods.CancellationRefundReversal,
            ReferenceNo = string.IsNullOrWhiteSpace(request.RefundReturnReferenceNo)
                ? refundPayment.ReferenceNo
                : request.RefundReturnReferenceNo.Trim(),
            MethodType = refundPayment.MethodType,
            CashBoxId = refundPayment.CashBoxId,
            BankAccountId = refundPayment.BankAccountId,
            RecordedByUserId = currentUser.UserId,
        };
        dbContext.Payments.Add(reversal);

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = policy.AgencyId,
            UserId = currentUser.UserId,
            UserDisplayName = currentUser.DisplayName,
            EntityType = nameof(Payment),
            EntityId = reversal.Id,
            PolicyId = policy.Id,
            Action = AuditAction.PaymentRecorded,
            Description = $"دریافت برگشت مبلغ ابطال بیمه‌نامهٔ {policy.PolicyNumber}: {refundAmount:#,0} تومان",
            OccurredAt = now,
            IpAddress = CurrentRequestContext.IpAddress,
        });

        return null;
    }

    /// <summary>
    /// مطالبه از مشتری — records the debt a cancellation leaves behind: the premium share for the
    /// coverage that already elapsed (what the insurer keeps and the agency has paid) minus the
    /// money actually collected from the customer. This receivable is where that debt stays for the
    /// customer file and aging report once the policy is cancelled.
    /// </summary>
    private void AddCancellationReceivable(Policy policy, DateOnly cancelDate, decimal collected = 0m)
    {
        var debt = CancellationDebtCalculator.Debt(
            policy.TotalReceivable, collected, policy.StartDate, policy.EndDate, cancelDate);
        if (debt <= 0m)
        {
            return;
        }

        dbContext.CustomerReceivables.Add(new CustomerReceivable
        {
            AgencyId = policy.AgencyId,
            CustomerId = policy.CustomerId,
            PolicyId = policy.Id,
            Amount = debt,
            IssuedOn = cancelDate,
        });
    }

    /// <summary>Shared guard for cancel/reopen. Returns what blocks the transition, or null.</summary>
    private async Task<string?> CancellationBlockerAsync(Guid policyId, CancellationToken ct)
    {
        // Any payment row against this policy — down payment / full payment (hint = policy.Id) or
        // an installment payment (hint = installment.Id) — means money changed hands.
        var policyInstallmentIds = dbContext.Installments.AsNoTracking()
            .Where(i => i.PolicyId == policyId)
            .Select(i => i.Id);
        var anyPayment = await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => !p.IsDeleted
                && (p.InstallmentIdHint == policyId || policyInstallmentIds.Contains(p.InstallmentIdHint)), ct);
        if (anyPayment)
        {
            return "این بیمه‌نامه پرداخت ثبت‌شده دارد";
        }

        // Belt-and-suspenders: a settled installment without a visible payment row (manual
        // settlement edge case) also blocks.
        var settledInstallmentExists = await dbContext.Installments.AsNoTracking()
            .AnyAsync(i => i.PolicyId == policyId && i.Status == InstallmentStatus.Settled, ct);
        return settledInstallmentExists ? "این بیمه‌نامه اقساط تسویه‌شده دارد" : null;
    }

    private async Task ForfeitPendingCommissionsAsync(Guid policyId, CancellationToken ct)
    {
        var marketerSlices = await dbContext.CommissionEntries
            .Where(c => c.PolicyId == policyId && c.Status == CommissionStatus.Pending)
            .ToListAsync(ct);
        foreach (var slice in marketerSlices)
        {
            slice.Status = CommissionStatus.Forfeited;
        }

        var agencySlices = await dbContext.AgencyCommissionEntries
            .Where(c => c.PolicyId == policyId && c.Status == CommissionStatus.Pending)
            .ToListAsync(ct);
        foreach (var slice in agencySlices)
        {
            slice.Status = CommissionStatus.Forfeited;
        }
    }

    /// <summary>
    /// Restores slices forfeited at cancellation to the status the money actually supports: a
    /// slice whose installment is settled (or the down-payment slice when its receipt exists) is
    /// Payable again, the rest go back to Pending. The agency's full-policy slice on a cash policy
    /// is re-derived by <see cref="SyncCashPolicyCommissionAsync"/> so ReleasedAmount follows the
    /// collected money. Paid slices were never forfeited and are not touched.
    /// </summary>
    private async Task RestoreForfeitedCommissionsAsync(
        Policy policy, IReadOnlyList<Installment> installments, DateTimeOffset now, CancellationToken ct)
    {
        var downPaymentReceived = policy.DownPayment > 0m && await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => p.InstallmentIdHint == policy.Id && p.Method == DownPaymentMethod && !p.IsDeleted, ct);
        var settledIds = installments
            .Where(i => i.Status == InstallmentStatus.Settled)
            .Select(i => i.Id)
            .ToHashSet();
        bool IsPayable(Guid? installmentId) =>
            installmentId is null ? downPaymentReceived : settledIds.Contains(installmentId.Value);

        // A policy with no marketer has its slices forfeited by SetMarketer on purpose; those stay
        // forfeited. Only slices forfeited by the cancellation itself are restored.
        if (policy.MarketerId is not null)
        {
            var marketerSlices = await dbContext.CommissionEntries
                .Where(c => c.PolicyId == policy.Id && c.Status == CommissionStatus.Forfeited)
                .ToListAsync(ct);
            foreach (var slice in marketerSlices)
            {
                var payable = IsPayable(slice.InstallmentId);
                slice.Status = payable ? CommissionStatus.Payable : CommissionStatus.Pending;
                slice.EligibleAt = payable ? now : null;
            }
        }

        var agencySlices = await dbContext.AgencyCommissionEntries
            .Where(c => c.PolicyId == policy.Id && c.Status == CommissionStatus.Forfeited)
            .ToListAsync(ct);
        foreach (var slice in agencySlices)
        {
            if (slice.IsFullPolicySlice)
            {
                // Re-derived below through the same path every cash receipt uses.
                slice.Status = CommissionStatus.Pending;
                slice.EligibleAt = null;
                continue;
            }

            var payable = IsPayable(slice.InstallmentId);
            slice.Status = payable ? CommissionStatus.Payable : CommissionStatus.Pending;
            slice.EligibleAt = payable ? now : null;
            slice.ReleasedAmount = payable ? slice.Amount : 0m;
        }

        if (!policy.IsInstallment && agencySlices.Any(s => s.IsFullPolicySlice))
        {
            var collected = await PolicyCollectedAsync(policy.Id, ct);
            await SyncCashPolicyCommissionAsync(policy, collected, now, ct);
        }
    }

    /// <summary>Trim, reject blank, and cap to the 300-char column. Null means the caller must
    /// return a validation problem (reason is mandatory).</summary>
    private static string? NormalizeStatusReason(string? reason)
    {
        var trimmed = reason?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        return trimmed.Length > 300 ? trimmed[..300] : trimmed;
    }

    /// <summary>CLAUDE.md rule 11 — a cheque's CashBoxId must point at a real cash box inside the
    /// caller's agency. RLS scopes the lookup; an invisible box reads as "not found", never as an
    /// FK violation the user can't act on.</summary>
    private async Task<string?> CashBoxExistsAsync(Guid cashBoxId, CancellationToken ct) =>
        await dbContext.CashBoxes.AsNoTracking().AnyAsync(c => c.Id == cashBoxId && c.IsActive, ct)
            ? null
            : "صندوق فعال انتخاب‌شده یافت نشد.";

    private async Task<string?> BankAccountExistsAsync(Guid bankAccountId, CancellationToken ct) =>
        await dbContext.BankAccounts.AsNoTracking().AnyAsync(a => a.Id == bankAccountId && a.IsActive, ct)
            ? null
            : "حساب بانکی فعال انتخاب‌شده یافت نشد.";

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });
}

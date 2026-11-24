using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Commission;
using Aqsat.Application.Common;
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
public sealed class PoliciesController(
    AppDbContext dbContext, IHolidayChecker holidayChecker, ICurrentUserContext currentUser,
    PolicyNumberSuggestionService numberSuggestionService,
    Aqsat.Infrastructure.Customers.CustomerCreationService customerCreationService,
    RiskIssuanceGateService issuanceGate)
    : ControllerBase
{
    /// <summary>The marker ReportsController's cash-basis P&amp;L filters on to recognize a
    /// down-payment Payment (which carries no PaymentAllocation rows, since it isn't collected
    /// against any specific installment).</summary>
    public const string DownPaymentMethod = WellKnownPaymentMethods.DownPayment;

    public sealed record UpdatePolicyNumberRequest(string PolicyNumber);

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
            suggestion.InsurerName, suggestion.Separator, suggestion.LineCode, suggestion.AgencyCode,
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

        await tx.CommitAsync(ct);

        return Ok(new CreatePolicyResultDto(policy.Id, policy.PolicyNumber, customerId));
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

    /// <summary>Non-installment policies never generate Installment rows, so they have no
    /// per-installment settlement event to flip a commission slice payable on — this is that event,
    /// for the whole policy at once. Idempotent the same way RecordPaymentAsync is (rule 24):
    /// InstallmentIdHint = policy.Id is safe here since IsInstallment policies never reach
    /// GenerateScheduleAsync's own down-payment receipt, so there is no hint collision.</summary>
    [HttpPost("{id:guid}/record-full-payment")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    [Authorize(Policy = Permissions.PaymentWrite)]
    public async Task<ActionResult<RecordFullPaymentResultDto>> RecordFullPayment(
        Guid id, RecordFullPaymentRequest request, CancellationToken ct)
    {
        if (request.Amount <= 0)
        {
            return ValidationProblem("مبلغ پرداخت باید مثبت باشد.");
        }

        if (!PaymentDateValidator.IsValid(request.PaidOn))
        {
            return ValidationProblem(PaymentDateValidator.ErrorMessage);
        }

        // Same B16 rule as the installment receipt form — Method feeds report groupings.
        if (!WellKnownPaymentMethods.OperatorMethodLabels.Contains(request.Method))
        {
            return ValidationProblem("روش پرداخت نامعتبر است.");
        }

        var methodType = request.MethodType ?? PaymentMethod.Cash;
        var cashBoxId = methodType == PaymentMethod.Cheque && request.Cheque is not null
            ? request.Cheque.CashBoxId
            : request.CashBoxId;
        if (methodType == PaymentMethod.Cash && cashBoxId is null)
        {
            var boxes = await dbContext.CashBoxes.AsNoTracking().Where(c => c.IsActive)
                .OrderBy(c => c.Id).Select(c => (Guid?)c.Id).Take(2).ToListAsync(ct);
            if (boxes.Count != 1)
                return ValidationProblem(boxes.Count == 0
                    ? "برای پرداخت نقدی صندوق فعال انتخاب کنید."
                    : "چند صندوق فعال وجود دارد؛ صندوق پرداخت را انتخاب کنید.");
            cashBoxId = boxes[0];
        }
        var paymentShapeError = OperatorPaymentValidator.Validate(
            request.Method, methodType, cashBoxId, request.BankAccountId, request.Cheque);
        if (paymentShapeError is not null)
        {
            return ValidationProblem(paymentShapeError);
        }
        if (methodType == PaymentMethod.Cash && await CashBoxExistsAsync(cashBoxId!.Value, ct) is { } cashBoxError)
        {
            return ValidationProblem(cashBoxError);
        }
        if (methodType == PaymentMethod.BankTransfer && await BankAccountExistsAsync(request.BankAccountId!.Value, ct) is { } bankError)
        {
            return ValidationProblem(bankError);
        }

        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.Status is not (PolicyStatus.Active or PolicyStatus.PendingConfirmation))
        {
            return ValidationProblem("برای بیمه‌نامهٔ لغوشده یا نهایی‌نشده نمی‌توان پرداخت ثبت کرد.");
        }

        if (policy.IsInstallment)
        {
            return ValidationProblem("این بیمه‌نامه اقساطی است؛ از فرم ثبت پرداخت قسط استفاده کنید.");
        }

        if (request.Amount != policy.TotalReceivable)
        {
            return ValidationProblem("مبلغ پرداخت کامل باید دقیقاً برابر مبلغ کل بیمه‌نامه باشد.");
        }

        // Serialize the policy-scoped uniqueness check with the insert. The pre-check alone could
        // allow two requests with different dates to both create a full-policy receipt.
        await using var paymentTx = await dbContext.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);

        var existing = await dbContext.Payments.AsNoTracking().FirstOrDefaultAsync(
            p => p.InstallmentIdHint == policy.Id && p.Method != DownPaymentMethod && !p.IsDeleted, ct);
        if (existing is not null)
        {
            return Ok(new RecordFullPaymentResultDto(existing.Id, existing.Amount));
        }

        var existingSameSubmission = await dbContext.Payments.AsNoTracking().FirstOrDefaultAsync(
            p => p.InstallmentIdHint == policy.Id && p.PaidOn == request.PaidOn && p.Amount == request.Amount, ct);
        if (existingSameSubmission is not null)
        {
            return Ok(new RecordFullPaymentResultDto(existingSameSubmission.Id, existingSameSubmission.Amount));
        }

        var occurredAt = DateTimeOffset.UtcNow;
        var payment = new Payment
        {
            AgencyId = policy.AgencyId,
            CustomerId = policy.CustomerId,
            InstallmentIdHint = policy.Id,
            Amount = request.Amount,
            PaidOn = request.PaidOn,
            Method = request.Method,
            ReferenceNo = request.ReferenceNo,
            MethodType = methodType,
            CashBoxId = cashBoxId,
            BankAccountId = request.BankAccountId,
            RecordedByUserId = currentUser.UserId,
        };

        if (payment.MethodType == PaymentMethod.Cheque)
        {
            if (request.Cheque is null)
            {
                return ValidationProblem("برای پرداخت چکی، مشخصات چک الزامی است.");
            }

            var chequeError = ChequeDetailsValidator.Validate(request.Cheque)
                ?? await CashBoxExistsAsync(request.Cheque.CashBoxId, ct);
            if (chequeError is not null)
            {
                return ValidationProblem(chequeError);
            }

            dbContext.PaymentCheques.Add(new PaymentCheque
            {
                AgencyId = policy.AgencyId,
                Payment = payment,
                PolicyId = policy.Id,
                ChequeNumber = request.Cheque.ChequeNumber.Trim(),
                BankName = request.Cheque.BankName.Trim(),
                DueDate = request.Cheque.DueDate,
                PresenterName = request.Cheque.PresenterName.Trim(),
                CashBoxId = request.Cheque.CashBoxId,
                Status = CollateralStatus.Held,
            });
        }

        dbContext.Payments.Add(payment);

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = policy.AgencyId,
            UserId = currentUser.UserId,
            UserDisplayName = currentUser.DisplayName,
            EntityType = nameof(Payment),
            EntityId = payment.Id,
            PolicyId = policy.Id,
            Action = AuditAction.PaymentRecorded,
            Description = $"ثبت پرداخت کامل بیمه‌نامهٔ {policy.PolicyNumber}",
            OccurredAt = occurredAt,
            IpAddress = CurrentRequestContext.IpAddress,
        });

        // The single full-policy commission slice is created lazily here rather than at issuance
        // (docs-plan default: imported policies rarely have AgencyCommissionPercent set until the
        // agent backfills it via the PUT above, well after issuance) and immediately flipped
        // Payable, mirroring the down-payment slice's "money in hand = payable now" rule.
        if (policy.AgencyCommissionPercent is { } ratePercent)
        {
            var entry = await dbContext.AgencyCommissionEntries
                .FirstOrDefaultAsync(e => e.PolicyId == policy.Id && e.IsFullPolicySlice, ct);
            if (entry is null)
            {
                entry = new AgencyCommissionEntry
                {
                    AgencyId = policy.AgencyId,
                    PolicyId = policy.Id,
                    InstallmentId = null,
                    IsFullPolicySlice = true,
                    BasePortion = policy.NetPremium,
                    RatePercent = ratePercent,
                    Amount = Math.Round(policy.NetPremium * ratePercent / 100m, 0, MidpointRounding.AwayFromZero),
                    Status = CommissionStatus.Pending,
                };
                dbContext.AgencyCommissionEntries.Add(entry);
            }

            if (entry.Status == CommissionStatus.Pending)
            {
                entry.Status = CommissionStatus.Payable;
                entry.EligibleAt = occurredAt;
            }
        }

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            foreach (var entry in dbContext.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
            {
                entry.State = EntityState.Detached;
            }

            var raced = await dbContext.Payments.AsNoTracking().FirstOrDefaultAsync(
                p => p.InstallmentIdHint == policy.Id && p.PaidOn == request.PaidOn && p.Amount == request.Amount, ct);
            if (raced is not null)
            {
                return Ok(new RecordFullPaymentResultDto(raced.Id, raced.Amount));
            }

            return ValidationProblem("خطای پایگاه‌داده هنگام ثبت پرداخت.");
        }

        await paymentTx.CommitAsync(ct);
        return Ok(new RecordFullPaymentResultDto(payment.Id, payment.Amount));
    }

    /// <summary>Backs فهرست بیمه‌نامه‌ها / بیمه‌نامه‌های اقساطی / باطل‌شده‌ها — one filtered list,
    /// same shape the CollateralPage payload pattern already established for one page serving
    /// several nav items.</summary>
    [HttpGet]
    [Authorize(Policy = Permissions.PolicyRead)]
    public async Task<ActionResult<IReadOnlyList<PolicyListItemDto>>> List(
        [FromQuery] string? search, [FromQuery] string? status, [FromQuery] bool? isInstallment, CancellationToken ct)
    {
        var query = dbContext.Policies.AsNoTracking().Include(p => p.InsuranceLine).Include(p => p.Customer).AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var normalized = DigitNormalizer.ToLatin(term);

            // docs/TASK-24-POLICY-NUMBER.md §8 — four input shapes, OR'd together rather than
            // strictly disambiguated (a 4-digit term is genuinely ambiguous between a full "1405"
            // year and a "1110" line code per the doc's own table): full number substring match,
            // serial with-or-without leading zeros, year (3 or 4 digit), and line code.
            if (normalized.Length > 0 && normalized.All(char.IsAsciiDigit))
            {
                var paddedSerial = normalized.PadLeft(6, '0');
                int? candidateYear = normalized.Length switch
                {
                    3 => 1000 + int.Parse(normalized),
                    4 => int.Parse(normalized),
                    _ => null,
                };

                query = query.Where(p =>
                    p.PolicyNumber.Contains(term)
                    || p.Customer.FullName.Contains(term)
                    || p.PnSerial == normalized
                    || p.PnSerial == paddedSerial
                    || (candidateYear != null && p.PnYear == candidateYear)
                    || p.PnLineCode == normalized
                    || (p.Customer.Mobile != null && p.Customer.Mobile.Contains(normalized))
                    || (p.Customer.NationalId != null && p.Customer.NationalId.Contains(normalized))
                    || (p.Vehicle != null && p.Vehicle.PlateNormalized != null
                        && p.Vehicle.PlateNormalized.Contains(normalized)));
            }
            else
            {
                query = query.Where(p =>
                    p.PolicyNumber.Contains(term)
                    || p.Customer.FullName.Contains(term)
                    || (p.Customer.Mobile != null && p.Customer.Mobile.Contains(normalized))
                    || (p.Customer.NationalId != null && p.Customer.NationalId.Contains(normalized))
                    || (p.Vehicle != null && p.Vehicle.PlateNormalized != null
                        && p.Vehicle.PlateNormalized.Contains(normalized)));
            }
        }

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<PolicyStatus>(status, ignoreCase: true, out var parsedStatus))
        {
            query = query.Where(p => p.Status == parsedStatus);
        }

        if (isInstallment is { } flag)
        {
            query = query.Where(p => p.IsInstallment == flag);
        }

        var policies = await query.OrderByDescending(p => p.IssueDate).Take(300).ToListAsync(ct);
        var policyIds = policies.Select(p => p.Id).ToList();

        var balanceByPolicy = await dbContext.Installments.AsNoTracking()
            .Where(i => policyIds.Contains(i.PolicyId))
            .GroupBy(i => i.PolicyId)
            .Select(g => new { PolicyId = g.Key, Balance = g.Sum(i => i.Amount - i.PaidAmount) })
            .ToDictionaryAsync(g => g.PolicyId, g => g.Balance, ct);

        var result = policies
            .Select(p => new PolicyListItemDto(
                p.Id, p.PolicyNumber, p.Customer.FullName, p.InsuranceLine.NameFa, p.Status.ToString(),
                p.IsInstallment, p.TotalReceivable, balanceByPolicy.GetValueOrDefault(p.Id), p.IssueDate))
            .ToList();

        return Ok(result);
    }

    private static bool IsEmptyVehicle(VehicleInput? vehicle) =>
        vehicle is null || (string.IsNullOrWhiteSpace(vehicle.Plate) && string.IsNullOrWhiteSpace(vehicle.Vin)
            && string.IsNullOrWhiteSpace(vehicle.Chassis) && string.IsNullOrWhiteSpace(vehicle.PlateTwoDigit));

    /// <summary>Imported policies flagged installment but not yet scheduled — the batch grid's
    /// worklist. InstallmentCount == 0 is the "not yet scheduled" marker Task 6/7's import commit
    /// leaves behind.</summary>
    [HttpGet("pending-schedule")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<IReadOnlyList<PendingSchedulePolicyDto>>> PendingSchedule(CancellationToken ct)
    {
        var policies = await dbContext.Policies
            .AsNoTracking()
            .Where(p => p.IsInstallment && p.InstallmentCount == 0)
            .Include(p => p.Customer)
            .OrderBy(p => p.PolicyNumber)
            .Select(p => new PendingSchedulePolicyDto(p.Id, p.PolicyNumber, p.Customer.FullName, p.ContractName, p.NetPremium + p.ServiceFee))
            .ToListAsync(ct);

        return Ok(policies);
    }

    [HttpGet("{id:guid}/suggest-down-payment")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<decimal>> SuggestDownPayment(Guid id, [FromQuery] int installmentCount, CancellationToken ct)
    {
        if (installmentCount <= 0)
        {
            return ValidationProblem("تعداد اقساط باید مثبت باشد.");
        }

        var policy = await dbContext.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        return Ok(DownPaymentSuggester.Suggest(policy.TotalReceivable, installmentCount));
    }

    [HttpPost("{id:guid}/schedule")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<ScheduleResultDto>> Schedule(Guid id, ScheduleRequest request, CancellationToken ct)
    {
        var (result, error) = await GenerateScheduleAsync(id, request.DownPayment, request.InstallmentCount, request.DownPaymentDueDate, ct);
        return error is not null ? ValidationProblem(error) : Ok(result);
    }

    [HttpPost("schedule-batch")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<IReadOnlyList<BatchScheduleResultDto>>> ScheduleBatch(
        IReadOnlyList<BatchScheduleItem> items, CancellationToken ct)
    {
        var results = new List<BatchScheduleResultDto>();
        foreach (var item in items)
        {
            var (result, error) = await GenerateScheduleAsync(item.PolicyId, item.DownPayment, item.InstallmentCount, downPaymentDueDate: null, ct);
            results.Add(new BatchScheduleResultDto(item.PolicyId, result, error));
        }

        return Ok(results);
    }

    /// <summary>Stage 4/7 — the actual money-in-hand event for a scheduled policy's down payment,
    /// decoupled from /schedule itself (which only sizes the installments). Flips the down-payment
    /// slice of both CommissionEntry (marketer) and AgencyCommissionEntry Payable, mirroring
    /// RecordPaymentAsync's per-installment flip. Idempotent the same way (rule 24):
    /// InstallmentIdHint = policy.Id, unique per (AgencyId, PaidOn, Amount).</summary>
    [HttpPost("{id:guid}/receive-down-payment")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    [Authorize(Policy = Permissions.PaymentWrite)]
    public async Task<ActionResult<ReceiveDownPaymentResultDto>> ReceiveDownPayment(
        Guid id, ReceiveDownPaymentRequest request, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.Status is not (PolicyStatus.Active or PolicyStatus.PendingConfirmation))
        {
            return ValidationProblem("برای بیمه‌نامهٔ لغوشده یا نهایی‌نشده نمی‌توان پرداخت ثبت کرد.");
        }

        if (policy.InstallmentCount == 0)
        {
            return ValidationProblem("این بیمه‌نامه هنوز زمان‌بندی نشده است.");
        }

        // انسداد کامل (owner decision 2026-09-01) — a wizard-issued installment policy's down
        // payment cannot be recorded, manually or otherwise, until the portal verification chain
        // (fee paid → credit report → agency approval → customer contract approval) is done. The
        // online portal path satisfies this by construction: PayDownPaymentAsync only runs at
        // stage CustomerApproved. The owner's live switch releases the block (2026-10-06): with
        // verification off, a policy stuck mid-chain receipts exactly like a cash issuance.
        if (await VerificationGateActiveAsync(policy, ct))
        {
            var chainDone = await dbContext.CustomerPortalInvitations.AsNoTracking()
                .AnyAsync(i => i.PolicyId == policy.Id
                    && (i.Stage == PolicyVerificationStage.CustomerApproved || i.Stage == PolicyVerificationStage.Completed)
                    && !i.IsDeleted, ct);
            if (!chainDone)
            {
                return ValidationProblem(
                    "دریافت پیش‌پرداخت این بیمه‌نامهٔ اقساطی قبل از تکمیل اعتبارسنجی مشتری (پرداخت کارمزد، استعلام اعتباری، تأیید نمایندگی و تأیید قرارداد توسط مشتری) امکان‌پذیر نیست.");
            }
        }

        // Risk issuance gate for down payment — refuse if the customer's latest risk decision
        // is Decline and the agency gate is HardBlock or SoftBlock.
        var downGate = await issuanceGate.EvaluateAsync(policy.CustomerId, policy.AgencyId, ct);
        if (downGate.IsBlocked)
        {
            return ValidationProblem(downGate.Reason);
        }

        if (policy.DownPayment <= 0)
        {
            return ValidationProblem("این بیمه‌نامه پیش‌پرداختی ندارد.");
        }

        if (!PaymentDateValidator.IsValid(request.PaidOn))
        {
            return ValidationProblem(PaymentDateValidator.ErrorMessage);
        }

        var downMethodType = request.MethodType ?? PaymentMethod.Cash;
        var downMethodLabel = downMethodType switch
        {
            PaymentMethod.Cash => "نقدی",
            PaymentMethod.BankTransfer => "واریز بانکی",
            PaymentMethod.Cheque => "چک",
            PaymentMethod.PosDirect => "پوز مستقیم بیمه‌گر",
            _ => null,
        };
        var downCashBoxId = downMethodType == PaymentMethod.Cheque && request.Cheque is not null
            ? request.Cheque.CashBoxId
            : request.CashBoxId;
        if (downMethodType == PaymentMethod.Cash && downCashBoxId is null)
        {
            var boxes = await dbContext.CashBoxes.AsNoTracking().Where(c => c.IsActive)
                .OrderBy(c => c.Id).Select(c => (Guid?)c.Id).Take(2).ToListAsync(ct);
            if (boxes.Count != 1)
                return ValidationProblem(boxes.Count == 0
                    ? "برای پرداخت نقدی صندوق فعال انتخاب کنید."
                    : "چند صندوق فعال وجود دارد؛ صندوق پرداخت را انتخاب کنید.");
            downCashBoxId = boxes[0];
        }
        var shapeError = OperatorPaymentValidator.Validate(
            downMethodLabel ?? string.Empty, downMethodType,
            downCashBoxId, request.BankAccountId, request.Cheque);
        if (shapeError is not null)
        {
            return ValidationProblem(shapeError);
        }
        if (downMethodType == PaymentMethod.Cash && await CashBoxExistsAsync(downCashBoxId!.Value, ct) is { } cashBoxError)
        {
            return ValidationProblem(cashBoxError);
        }
        if (downMethodType == PaymentMethod.BankTransfer && await BankAccountExistsAsync(request.BankAccountId!.Value, ct) is { } bankError)
        {
            return ValidationProblem(bankError);
        }

        // A policy has one down-payment event, not one per date. The old date+amount dedupe key
        // allowed a second receipt on another date and corrupted cash/commission reports.
        // Serialize the one-down-payment-per-policy check with the insert; the existing composite
        // unique index (hint,date,amount) cannot catch a concurrent request using another date.
        await using var paymentTx = await dbContext.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);
        var existing = await dbContext.Payments.AsNoTracking().FirstOrDefaultAsync(
            p => p.InstallmentIdHint == policy.Id && p.Method == DownPaymentMethod && !p.IsDeleted, ct);
        if (existing is not null)
        {
            return Ok(new ReceiveDownPaymentResultDto(existing.Id, existing.Amount));
        }

        var occurredAt = DateTimeOffset.UtcNow;
        var payment = new Payment
        {
            AgencyId = policy.AgencyId,
            CustomerId = policy.CustomerId,
            InstallmentIdHint = policy.Id,
            Amount = policy.DownPayment,
            PaidOn = request.PaidOn,
            Method = DownPaymentMethod,
            ReferenceNo = request.ReferenceNo,
            MethodType = downMethodType,
            CashBoxId = downCashBoxId,
            BankAccountId = request.BankAccountId,
            RecordedByUserId = currentUser.UserId,
        };

        if (payment.MethodType == PaymentMethod.Cheque)
        {
            if (request.Cheque is null)
            {
                return ValidationProblem("برای پیش‌پرداخت چکی، مشخصات چک الزامی است.");
            }

            var chequeError = ChequeDetailsValidator.Validate(request.Cheque)
                ?? await CashBoxExistsAsync(request.Cheque.CashBoxId, ct);
            if (chequeError is not null)
            {
                return ValidationProblem(chequeError);
            }

            dbContext.PaymentCheques.Add(new PaymentCheque
            {
                AgencyId = policy.AgencyId,
                Payment = payment,
                PolicyId = policy.Id,
                ChequeNumber = request.Cheque.ChequeNumber.Trim(),
                BankName = request.Cheque.BankName.Trim(),
                DueDate = request.Cheque.DueDate,
                PresenterName = request.Cheque.PresenterName.Trim(),
                CashBoxId = request.Cheque.CashBoxId,
                Status = CollateralStatus.Held,
            });
        }

        dbContext.Payments.Add(payment);

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = policy.AgencyId,
            UserId = currentUser.UserId,
            UserDisplayName = currentUser.DisplayName,
            EntityType = nameof(Payment),
            EntityId = payment.Id,
            PolicyId = policy.Id,
            Action = AuditAction.PaymentRecorded,
            Description = $"ثبت پیش‌پرداخت بیمه‌نامهٔ {policy.PolicyNumber}",
            OccurredAt = occurredAt,
            IpAddress = CurrentRequestContext.IpAddress,
        });

        var downCommissionEntry = await dbContext.CommissionEntries
            .FirstOrDefaultAsync(c => c.PolicyId == policy.Id && c.InstallmentId == null, ct);
        if (downCommissionEntry is { Status: CommissionStatus.Pending })
        {
            downCommissionEntry.Status = CommissionStatus.Payable;
            downCommissionEntry.EligibleAt = occurredAt;
        }

        var downAgencyEntry = await dbContext.AgencyCommissionEntries
            .FirstOrDefaultAsync(c => c.PolicyId == policy.Id && c.InstallmentId == null && !c.IsFullPolicySlice, ct);
        if (downAgencyEntry is { Status: CommissionStatus.Pending })
        {
            downAgencyEntry.Status = CommissionStatus.Payable;
            downAgencyEntry.EligibleAt = occurredAt;
        }

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            foreach (var entry in dbContext.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
            {
                entry.State = EntityState.Detached;
            }

            var raced = await dbContext.Payments.AsNoTracking().FirstOrDefaultAsync(
                p => p.InstallmentIdHint == policy.Id && p.PaidOn == request.PaidOn && p.Amount == policy.DownPayment, ct);
            if (raced is not null)
            {
                return Ok(new ReceiveDownPaymentResultDto(raced.Id, raced.Amount));
            }

            return ValidationProblem("خطای پایگاه‌داده هنگام ثبت پیش‌پرداخت.");
        }

        await paymentTx.CommitAsync(ct);
        return Ok(new ReceiveDownPaymentResultDto(payment.Id, payment.Amount));
    }

    private async Task<(ScheduleResultDto? Result, string? Error)> GenerateScheduleAsync(
        Guid policyId, decimal downPayment, int installmentCount, DateOnly? downPaymentDueDate, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == policyId, ct);
        if (policy is null)
        {
            return (null, "بیمه‌نامه یافت نشد.");
        }

        // Schedule rows and both commission ledgers form one financial unit of work. A partial
        // save used to leave a scheduled policy with no commission (and no way to retry, because
        // InstallmentCount was already set), so the database transaction is now the boundary.
        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);

        if (policy.InstallmentCount > 0)
        {
            return (null, "این بیمه‌نامه قبلاً زمان‌بندی شده است.");
        }

        if (!policy.IsInstallment)
        {
            return (null, "بیمه‌نامه نقدی اقساط ندارد و قابل زمان‌بندی نیست.");
        }

        if (policy.Status is not (PolicyStatus.Active or PolicyStatus.PendingConfirmation))
        {
            return (null, "بیمه‌نامه لغوشده یا نهایی‌نشده قابل زمان‌بندی نیست.");
        }

        if (installmentCount <= 0 || installmentCount > 120)
        {
            return (null, "تعداد اقساط باید بین ۱ و ۱۲۰ باشد.");
        }

        if (downPayment < 0 || downPayment >= policy.TotalReceivable)
        {
            return (null, "پیش‌پرداخت نامعتبر است.");
        }

        if (policy.EndDate < DueDateCalculator.CalculateDueDate(policy.StartDate, installmentCount))
        {
            return (null, "تاریخ سررسید آخرین قسط نمی‌تواند بعد از تاریخ پایان بیمه‌نامه باشد.");
        }

        var orgSettings = await dbContext.OrgSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.OrganizationId == policy.AgencyId, ct);
        // OrgSettings may not exist yet for every agency — the entity's own defaults (rule: never
        // hard-coded constants in business logic) apply when it doesn't.
        var maxInstallments = orgSettings?.MaxInstallments ?? 9;
        var shiftOnHoliday = orgSettings?.ShiftOnHoliday ?? true;
        var deadlineDays = orgSettings?.SettlementDeadlineDays ?? 3;

        var amounts = InstallmentAmountCalculator.CalculateAmounts(policy.TotalReceivable, downPayment, installmentCount);

        var installments = new List<Installment>(installmentCount);
        for (var seq = 1; seq <= installmentCount; seq++)
        {
            var dueDate = DueDateCalculator.CalculateDueDate(policy.StartDate, seq);
            var deadline = await DueDateCalculator.CalculateSettlementDeadlineAsync(dueDate, deadlineDays, shiftOnHoliday, holidayChecker, ct);

            installments.Add(new Installment
            {
                AgencyId = policy.AgencyId,
                PolicyId = policy.Id,
                SeqNo = seq,
                DueDate = dueDate,
                SettlementDeadline = deadline,
                Amount = amounts[seq - 1],
                Status = InstallmentStatus.Unpaid,
            });
        }

        dbContext.Installments.AddRange(installments);
        policy.DownPayment = downPayment;
        policy.InstallmentCount = installmentCount;
        policy.DownPaymentDueDate = downPaymentDueDate;

        await dbContext.SaveChangesAsync(ct);

        if (policy.MarketerId is { } marketerId && policy.MarketerRatePercent is { } ratePercent)
        {
            var slices = CommissionGenerator.Generate(
                policy.NetPremium, ratePercent, policy.TotalReceivable, downPayment,
                installments.Select(i => (i.Id, i.Amount)).ToList());

            foreach (var slice in slices)
            {
                dbContext.CommissionEntries.Add(new CommissionEntry
                {
                    AgencyId = policy.AgencyId,
                    MarketerId = marketerId,
                    PolicyId = policy.Id,
                    InstallmentId = slice.InstallmentId,
                    BasePortion = slice.BasePortion,
                    RatePercent = ratePercent,
                    Amount = slice.Amount,
                    Status = CommissionStatus.Pending,
                });
            }

            await dbContext.SaveChangesAsync(ct);
        }

        // Mirrors the marketer commission generation immediately above, minus the MarketerId
        // dimension — same CommissionGenerator, same rounding/proportional-slice guarantee, only
        // runs when a rate was actually locked at issuance (stage 2/7).
        if (policy.AgencyCommissionPercent is { } agencyRatePercent)
        {
            var agencySlices = CommissionGenerator.Generate(
                policy.NetPremium, agencyRatePercent, policy.TotalReceivable, downPayment,
                installments.Select(i => (i.Id, i.Amount)).ToList());

            foreach (var slice in agencySlices)
            {
                dbContext.AgencyCommissionEntries.Add(new AgencyCommissionEntry
                {
                    AgencyId = policy.AgencyId,
                    PolicyId = policy.Id,
                    InstallmentId = slice.InstallmentId,
                    IsFullPolicySlice = false,
                    BasePortion = slice.BasePortion,
                    RatePercent = agencyRatePercent,
                    Amount = slice.Amount,
                    Status = CommissionStatus.Pending,
                });
            }

            await dbContext.SaveChangesAsync(ct);
        }

        var dto = new ScheduleResultDto(
            policy.Id,
            installmentCount > maxInstallments,
            installments.Select(i => new InstallmentDto(i.SeqNo, i.DueDate, i.Amount)).ToList());

        await tx.CommitAsync(ct);
        return (dto, null);
    }

    /// <summary>«ثبت دریافت» — everything a receipt-recording page needs about one policy in a
    /// single call: scheduled?, down payment already received?, which installments are still open,
    /// and (non-installment) whether the one full payment already landed.</summary>
    [HttpGet("{id:guid}/receipt-status")]
    [Authorize(Policy = Permissions.PolicyRead)]
    public async Task<ActionResult<PolicyReceiptStatusDto>> ReceiptStatus(Guid id, CancellationToken ct)
    {
        var policy = await dbContext.Policies.AsNoTracking()
            .Include(p => p.Customer)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        var isScheduled = policy.InstallmentCount > 0;

        var downPaymentReceived = policy.DownPayment > 0 && await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => p.InstallmentIdHint == policy.Id && p.Method == DownPaymentMethod, ct);

        var openInstallments = await dbContext.Installments.AsNoTracking()
            .Where(i => i.PolicyId == policy.Id && i.Status != InstallmentStatus.Settled)
            .OrderBy(i => i.SeqNo)
            .Select(i => new OpenInstallmentRow(i.Id, i.SeqNo, i.DueDate, i.Amount, i.Balance, i.Status.ToString()))
            .ToListAsync(ct);

        // A non-installment policy's one "record-full-payment" receipt carries no Method sentinel —
        // any Payment hinting at this policy that isn't the down-payment marker is the full payment.
        var isFullyPaid = !policy.IsInstallment && await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => p.InstallmentIdHint == policy.Id && p.Method != DownPaymentMethod, ct);

        return Ok(new PolicyReceiptStatusDto(
            policy.Id, policy.PolicyNumber, policy.Customer.FullName, policy.IsInstallment, isScheduled,
            policy.TotalReceivable, policy.DownPayment, downPaymentReceived, openInstallments, isFullyPaid));
    }

    /// <summary>
    /// docs/TASKS.md Task 17 — the policy file: installments, endorsements, commission, and a
    /// history tab that is a single indexed query on AuditEntry.PolicyId (CLAUDE.md rule 28).
    /// </summary>
    [HttpGet("{id:guid}/file")]
    [Authorize(Policy = Permissions.PolicyRead)]
    public async Task<ActionResult<PolicyFileDto>> File(Guid id, CancellationToken ct)
    {
        var policy = await dbContext.Policies.AsNoTracking()
            .Include(p => p.InsuranceLine)
            .Include(p => p.Customer)
            .Include(p => p.Marketer)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        var installmentEntities = await dbContext.Installments.AsNoTracking()
            .Where(i => i.PolicyId == id)
            .OrderBy(i => i.SeqNo)
            .ToListAsync(ct);

        var installmentIds = installmentEntities.Select(i => i.Id).ToList();

        var latestPaymentDates = await dbContext.PaymentAllocations.AsNoTracking()
            .Where(pa => installmentIds.Contains(pa.InstallmentId) && pa.Payment != null && !pa.Payment.IsDeleted)
            .GroupBy(pa => pa.InstallmentId)
            .Select(g => new { InstallmentId = g.Key, LatestPaidOn = g.Max(pa => pa.Payment.PaidOn) })
            .ToDictionaryAsync(g => g.InstallmentId, g => g.LatestPaidOn, ct);

        var installments = installmentEntities
            .Select(i => new PolicyInstallmentDto(i.Id, i.SeqNo, i.DueDate, i.SettlementDeadline, i.Amount, i.PaidAmount, i.Balance, i.Status.ToString(), i.IsManuallyEdited,
                latestPaymentDates.TryGetValue(i.Id, out var paidOn) ? paidOn : (DateOnly?)null))
            .ToList();

        var endorsements = await dbContext.Endorsements.AsNoTracking()
            .Where(e => e.PolicyId == id)
            .OrderByDescending(e => e.IssueDate)
            .Select(e => new PolicyEndorsementDto(e.Id, e.EndorsementNo, e.Type, e.IssueDate, e.PremiumDelta, e.ServiceFeeDelta, e.Description))
            .ToListAsync(ct);

        var commissions = await dbContext.CommissionEntries.AsNoTracking()
            .Where(c => c.PolicyId == id)
            .Include(c => c.Installment)
            .OrderByDescending(c => c.EligibleAt)
            .Select(c => new PolicyCommissionRowDto(c.Id, c.Installment != null ? c.Installment.SeqNo : null, c.Amount, c.Status.ToString(), c.EligibleAt, c.PaidAt))
            .ToListAsync(ct);

        var timeline = await dbContext.AuditEntries.AsNoTracking()
            .Where(a => a.PolicyId == id)
            .OrderByDescending(a => a.OccurredAt)
            .Take(200)
            .Select(a => new TimelineEntryDto(a.UserDisplayName, a.OccurredAt, a.Description))
            .ToListAsync(ct);

        // Same single-source-of-truth received test as FinalizationReadinessErrorAsync (line ~534)
        // and TodayController.BuildDeferredDownPaymentsAsync — keep the three aligned.
        var downPaymentReceived = policy.DownPayment > 0 && await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => p.InstallmentIdHint == policy.Id && p.Method == DownPaymentMethod && !p.IsDeleted, ct);

        return Ok(new PolicyFileDto(
            policy.Id, policy.PolicyNumber, policy.CustomerId, policy.Customer.FullName, policy.InsuranceLine.NameFa, policy.Status.ToString(),
            policy.NetPremium, policy.ServiceFee, policy.TotalReceivable, policy.DownPayment,
            policy.DownPaymentDueDate, downPaymentReceived, policy.Marketer?.FullName,
            installments, endorsements, commissions, timeline));
    }

    /// <summary>
    /// Edits the policy number. Allowed only while the policy has not been finalized
    /// (status != Active). Once Active, the policy is locked — installments and documents
    /// have been issued with that number and it must not change.
    /// The same-number check is case-insensitive and scoped to the caller's agency (RLS), so
    /// a duplicate across agencies is not detected (they can't see each other's policies).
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

        if (policy.Status == PolicyStatus.Active)
        {
            return ValidationProblem("شمارهٔ بیمه‌نامه پس از نهایی‌شدن قابل ویرایش نیست.");
        }

        var trimmed = request.PolicyNumber.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return ValidationProblem("شمارهٔ بیمه‌نامه نمی‌تواند خالی باشد.");
        }

        if (policy.PolicyNumber.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return NoContent(); // no-op, already correct
        }

        var duplicate = await dbContext.Policies.AsNoTracking()
            .AnyAsync(p => p.PolicyNumber == trimmed && !p.IsDeleted, ct);
        if (duplicate)
        {
            return ValidationProblem(DuplicateNumberMessage(Guid.Empty, false));
        }

        policy.PolicyNumber = trimmed;
        await dbContext.SaveChangesAsync(ct);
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
    /// </summary>
    [HttpPut("{id:guid}/cancel")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult> Cancel(Guid id, CancellationToken ct)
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

        // Any payment row against this policy — down payment / full payment (hint = policy.Id) or
        // an installment payment (hint = installment.Id) — means money changed hands: no cancel.
        var policyInstallmentIds = dbContext.Installments.AsNoTracking()
            .Where(i => i.PolicyId == id)
            .Select(i => i.Id);
        var anyPayment = await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => !p.IsDeleted
                && (p.InstallmentIdHint == policy.Id || policyInstallmentIds.Contains(p.InstallmentIdHint)), ct);
        if (anyPayment)
        {
            return ValidationProblem(
                "این بیمه‌نامه پرداخت ثبت‌شده دارد و قابل لغو نیست. برای ابطال باید از مسیر اصلاحیهٔ بیمه استفاده شود.");
        }

        // Belt-and-suspenders: a settled installment without a visible payment row (manual
        // settlement edge case) also blocks cancellation.
        var settledInstallmentExists = await dbContext.Installments.AsNoTracking()
            .AnyAsync(i => i.PolicyId == id && i.Status == InstallmentStatus.Settled, ct);
        if (settledInstallmentExists)
        {
            return ValidationProblem(
                "این بیمه‌نامه اقساط تسویه‌شده دارد و قابل لغو نیست. برای ابطال باید از مسیر اصلاحیهٔ بیمه استفاده شود.");
        }

        policy.Status = PolicyStatus.Cancelled;
        await dbContext.SaveChangesAsync(ct);
        return NoContent();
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

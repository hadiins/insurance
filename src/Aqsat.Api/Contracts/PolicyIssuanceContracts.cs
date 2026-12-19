using System.ComponentModel.DataAnnotations;
using Aqsat.Domain.Enums;

namespace Aqsat.Api.Contracts;

/// <summary>Normalizes the wizard's dual-calendar vehicle model year. A year has no month/day, so
/// Jalali model years follow the standard +621 convention; Gregorian input is unchanged.</summary>
public static class VehicleManufactureYear
{
    public static int? Normalize(int? input)
    {
        if (input is not { } year) return null;
        var gregorian = year is >= 1300 and <= 1479 ? year + 621 : year;
        return gregorian is >= 1900 and <= 2100 ? gregorian : null;
    }
}

public sealed record InsuranceLineDto(
    Guid Id, Guid? ParentId, string Code, string NameFa, bool RequiresVehicle, bool RequiresProperty, bool RequiresOccupation, int SortOrder);

/// <summary>docs/TASK-25-IDENTITY-VEHICLE.md §5 — Plate is kept for the rare free-text/legacy path,
/// but the issuance form's plate component always sends the four structured parts, from which
/// PlateNormalized is derived server-side (never trusted from the client as a single string).
/// Length caps mirror the Vehicle columns (B14) — an oversized value otherwise reaches SQL Server
/// as a truncation 500 instead of a Persian 400.</summary>
public sealed record VehicleInput(
    [MaxLength(20)] string? Plate,
    [MaxLength(30)] string? Vin,
    [MaxLength(30)] string? Chassis,
    [MaxLength(60)] string? Make,
    [MaxLength(60)] string? Model, int? Year,
    byte? PlateType = null, [MaxLength(3)] string? PlateTwoDigit = null, [MaxLength(10)] string? PlateLetter = null,
    [MaxLength(5)] string? PlateThreeDigit = null, [MaxLength(2)] string? PlateIranCode = null,
    [MaxLength(30)] string? EngineNumber = null, [MaxLength(80)] string? VehicleType = null, int? ManufactureYear = null);

/// <summary>Length caps mirror the PropertySubject columns (B14).</summary>
public sealed record PropertySubjectInput(
    [MaxLength(400)] string Address, [MaxLength(10)] string? PostalCode,
    [MaxLength(60)] string? Type, decimal? Value, Guid? OccupationId = null);

/// <summary>
/// Deliberately excludes DownPayment/InstallmentCount — schedule generation is a separate step
/// (the existing POST /api/policies/{id}/schedule from Task 8), reused as-is rather than
/// duplicated. Field order in the frontend form follows docs/PHASE-1-SPEC.md §5, verbatim: line ->
/// customer -> insured subject -> premium -> service fee -> (down payment/schedule happens next).
/// </summary>
/// <summary>Length caps mirror the Policy/Customer columns (B14) — the guards in PoliciesController
/// catch empty/duplicate numbers, but an oversized string otherwise fails as a SQL truncation 500.</summary>
public sealed record CreatePolicyRequest(
    [MaxLength(40)] string PolicyNumber,
    Guid InsuranceLineId,
    Guid? CustomerId,
    [MaxLength(120)] string? CustomerFullName,
    [MaxLength(15)] string? CustomerMobile,
    [MaxLength(30)] string? CustomerNationalId,
    VehicleInput? Vehicle,
    PropertySubjectInput? Property,
    DateOnly IssueDate,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal NetPremium,
    decimal ServiceFee,
    Guid? MarketerId,
    [MaxLength(120)] string? PreviousInsurer,
    bool IsRenewal,
    /// <summary>What the insurer pays the agency — docs/TASKS.md Task 15's P&amp;L income line.
    /// Optional: a policy can be issued before this rate is known and backfilled later.</summary>
    decimal? AgencyCommissionPercent = null,
    /// <summary>docs/TASK-24-POLICY-NUMBER.md §2 — set when the number came from the "ورود دستی
    /// شمارهٔ کامل" escape hatch instead of the locked line/agency/year segments.</summary>
    bool PnManualEntry = false,
    /// <summary>docs/TASK-25-IDENTITY-VEHICLE.md §2/§3 — captured here so a manually-entered
    /// customer's IsProfileComplete can actually become true from this form, instead of always
    /// landing in the completion queue for fields the issuance form never asked for.</summary>
    string? CustomerFirstName = null,
    string? CustomerLastName = null,
    string? CustomerEmergencyMobile = null,
    string? CustomerAddress = null,
    string? CustomerPostalCode = null,
    /// <summary>The wizard's step-3 choice: "cash" or "installment". Cash settles via
    /// record-full-payment; an EXPLICIT "installment" arms the portal verification chain that
    /// Omitted keeps legacy installment semantics, but unlike the old code it can no longer arm
    /// IsInstallment=true while leaving RequiresVerification=false. Unknown values are rejected.
    string? PaymentType = null,
    /// <summary>Which insurer this policy was issued through — multi-insurer agencies need it to
    /// split the pending-remittance liability per insurer. Omitted → the agency's own insurer
    /// (Organization.InsurerName).</summary>
    [MaxLength(120)] string? InsurerName = null,
    /// <summary>Identity document of a NEWLY-registered customer (owner decision 2026-09-21) —
    /// Iranian needs a checksum-valid national ID, ForeignResident a 996-series ID,
    /// ForeignPassportOnly a passport. ForeignPassportOnly customers never run external credit
    /// inquiries. Ignored when CustomerId points at an existing customer.</summary>
    CustomerKind CustomerKind = CustomerKind.Iranian,
    [MaxLength(20)] string? CustomerPassportNumber = null,
    DateOnly? CustomerPassportExpiry = null,
    /// <summary>نام ضامن تاییدیه مشتری جدید — فقط هنگام ثبت مشتری جدید در گام ۱ emissions; انتخابی.</summary>
    [MaxLength(120)] string? CustomerGuarantorName = null,
    /// <summary>شماره همراه ضامن تاییدیه مشتری جدید — همراه با CustomerGuarantorName ثبت می‌شود.</summary>
    [MaxLength(15)] string? CustomerGuarantorMobile = null,
    /// <summary>عوارض قانونی حق بیمه — اختیاری. وقتی منبع، عوارض را جدا از حق بیمه می‌دهد، این
    /// مبلغ وارد می‌شود تا از پایهٔ پورسانت بازاریاب خارج بماند (Policy.Levies)؛ مبلغ قابل
    /// پرداخت مشتری (TotalReceivable) همچنان شامل آن است. صفر یعنی منبع عوارض جدا ندارد.</summary>
    decimal Levies = 0,
    /// <summary>Owner decision 2026-12-13 — the wizard's step-3 numbers travel WITH the issuance, so
    /// the policy and its schedule commit in one transaction and nothing exists before the operator
    /// confirms the preview. Omitted = the old two-step path (POST /{id}/schedule later).</summary>
    decimal? DownPayment = null,
    int? InstallmentCount = null,
    DateOnly? DownPaymentDueDate = null);

public sealed record CreatePolicyResultDto(
    Guid PolicyId, string PolicyNumber, Guid CustomerId, ScheduleResultDto? Schedule = null);

/// <summary>docs/TASK-24-POLICY-NUMBER.md §2/§3 — everything the issuance form needs to render the
/// locked segments and a live composed preview, without generating the official number itself.
/// LineCodes lists every active code of the chosen line (default first) so the form can let the
/// agency pick the right coverage type when a line has more than one.</summary>
public sealed record PolicyNumberSuggestionDto(
    string InsurerName,
    string Separator,
    string? LineCode,
    IReadOnlyList<PolicyNumberLineCodeDto> LineCodes,
    string? AgencyCode,
    string YearDisplay,
    int SerialLength,
    string SuggestedSerial,
    string? LastSerial,
    DateOnly? LastIssueDate,
    string? ComposedPreview,
    bool CanCompose);

public sealed record PolicyNumberLineCodeDto(string Code, string? Title, bool IsDefault);

/// <summary>docs/TASK-24-POLICY-NUMBER.md §6 — always non-blocking; an empty list means either no
/// mismatch or the number couldn't be parsed at all (nothing to compare).</summary>
public sealed record PolicyNumberWarningsDto(IReadOnlyList<string> Warnings);

/// <summary>Assigns (or clears, with MarketerId = null) the marketer of an existing policy. The
/// rate is never sent by the client: the server locks the marketer's active rate for the policy's
/// line, exactly like issuance does.</summary>
public sealed record SetPolicyMarketerRequest(Guid? MarketerId);

/// <summary>
/// اصلاح مبلغ بیمه‌نامه — corrects a premium typed wrong at issuance, before any money has moved.
/// The client sends the full new figures (not deltas): the operator is fixing a value, and a delta
/// form would force them to do the subtraction by hand. Reason is mandatory and rides into the
/// audit row. Rejected once any payment exists or an installment has money on it.
/// </summary>
public sealed record CorrectPolicyMoneyRequest(
    decimal NetPremium, decimal ServiceFee, decimal Levies, string? Reason = null);

/// <summary>What the corrected policy now owes — the total is recomputed server-side (VAT from
/// the issue-date rate), so the form never shows an arithmetic the ledger does not hold.</summary>
public sealed record CorrectPolicyMoneyResultDto(
    decimal NetPremium, decimal ServiceFee, decimal Levies, decimal VatAmount, decimal TotalReceivable);

/// <summary>One selectable marketer for the issuance form / policy file. RatePercent is the
/// marketer's rate for the relevant insurance line on the relevant date, or null when no active
/// rate is configured — the form surfaces that instead of letting the assignment silently produce
/// no commission.</summary>
public sealed record MarketerOptionDto(Guid Id, string FullName, decimal? RatePercent);
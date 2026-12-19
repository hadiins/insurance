namespace Aqsat.Api.Contracts;

public sealed record PolicyFileDto(
    Guid PolicyId,
    string PolicyNumber,
    Guid CustomerId,
    string CustomerFullName,
    string InsuranceLineNameFa,
    string Status,
    decimal NetPremium,
    decimal ServiceFee,
    /// <summary>عوارض قانونی — shown separately from the premium so the file explains why the
    /// marketer commission is smaller than premium × rate (Policy.Levies). Included in
    /// TotalReceivable; never in the commission base.</summary>
    decimal Levies,
    /// <summary>مالیات بر ارزش افزوده — locked at issuance from the dated VatRate effective on
    /// IssueDate. Included in TotalReceivable and in the installments; never income for the agency,
    /// never part of the marketer commission base.</summary>
    decimal VatAmount,
    decimal TotalReceivable,
    decimal DownPayment,
    /// <summary>The promised deferred-down-payment date (owner decision 2026-11-02) — previously
    /// invisible outside the Today panel, so the file could not answer «سررسید پیش‌پرداخت کی است».</summary>
    DateOnly? DownPaymentDueDate,
    /// <summary>Same test as FinalizationReadinessErrorAsync and BuildDeferredDownPaymentsAsync:
    /// a Payment row with InstallmentIdHint == policy.Id, Method = پیش‌پرداخت, not deleted.</summary>
    bool DownPaymentReceived,
    string? MarketerFullName,
    /// <summary>The assigned marketer's id — the file's «تغییر بازاریاب» picker preselects it.
    /// Null when no marketer is assigned.</summary>
    Guid? MarketerId,
    IReadOnlyList<PolicyInstallmentDto> Installments,
    IReadOnlyList<PolicyEndorsementDto> Endorsements,
    IReadOnlyList<PolicyCommissionRowDto> Commissions,
    IReadOnlyList<TimelineEntryDto> Timeline,
    /// <summary>Fields for the printable policy-preview tab (owner request 2026-12-19) — what was
    /// actually registered at issuance, read-only, nothing this DTO didn't already load elsewhere.</summary>
    DateOnly IssueDate,
    DateOnly StartDate,
    DateOnly EndDate,
    int InstallmentCount,
    string? InsurerName,
    string? VehiclePlate,
    string? VehicleType,
    int? VehicleManufactureYear,
    string? VehicleChassis,
    string? VehicleEngineNumber,
    string? VehicleVin,
    string? PropertyAddress,
    string? PropertyPostalCode,
    string? OccupationTitle,
    /// <summary>Whatever the operator typed as the cancellation reason, and when. Null for a
    /// policy cancelled by the credit chain's rejection (terminal) or never cancelled.</summary>
    string? CancellationReason = null,
    DateTimeOffset? CancelledAt = null,
    /// <summary>Optimistic-concurrency token for the endorsement form: it must post back the
    /// version it previewed, so a schedule edit made meanwhile cannot be silently overwritten.
    /// Base64 because JSON has no rowversion type.</summary>
    string? RowVersion = null,
    /// <summary>Active CancelPolicy cancellation only: the refund the customer received at
    /// cancellation and the fund it left, so the reopen form can ask the operator to confirm the
    /// customer returned it (the server then records the counter-payment). Null otherwise.</summary>
    PolicyCancellationRefundDto? CancellationRefund = null,
    /// <summary>Editable customer contact fields (the policy file's customer-edit dialog prefills
    /// from these; the customer row is shared across the customer's policies).</summary>
    PolicyCustomerContactDto? CustomerContact = null,
    /// <summary>Current insurance line id and flags for the info-correction dialog.</summary>
    Guid? InsuranceLineId = null, bool RequiresVehicle = false, bool RequiresProperty = false,
    bool RequiresOccupation = false,
    /// <summary>Structured vehicle fields for the info-correction form, so the plate edit receives
    /// its real parts instead of a read-only normalized string.</summary>
    PolicyVehicleCorrectionDto? VehicleDetails = null,
    PolicyPropertyCorrectionDto? PropertyDetails = null);

public sealed record PolicyVehicleCorrectionDto(
    int PlateType, string? PlateTwoDigit, string? PlateLetter, string? PlateThreeDigit,
    string? PlateIranCode, string? Plate, string? Vin, string? Chassis, string? Make, string? Model,
    int? Year, string? EngineNumber, string? VehicleType, int? ManufactureYear);

public sealed record PolicyPropertyCorrectionDto(
    string? Address, string? PostalCode, string? Type, decimal? Value, Guid? OccupationId,
    string? OccupationTitle);

public sealed record PolicyCancellationRefundDto(
    decimal Amount,
    DateOnly PaidOn,
    string? FundName,
    string? ReferenceNo);

public sealed record PolicyInstallmentDto(
    Guid Id, int SeqNo, DateOnly DueDate, DateOnly SettlementDeadline, decimal Amount, decimal PaidAmount, decimal Balance, string Status, bool IsManuallyEdited, DateOnly? PaidOn = null);

public sealed record PolicyEndorsementDto(
    Guid Id, string EndorsementNo, string Type, DateOnly IssueDate, decimal PremiumDelta, decimal ServiceFeeDelta, decimal LeviesDelta, string? Description);

public sealed record PolicyCommissionRowDto(
    Guid Id, int? InstallmentSeqNo, decimal Amount, string Status, DateTimeOffset? EligibleAt, DateTimeOffset? PaidAt);

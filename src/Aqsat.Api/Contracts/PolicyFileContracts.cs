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
    decimal TotalReceivable,
    decimal DownPayment,
    /// <summary>The promised deferred-down-payment date (owner decision 2026-11-02) — previously
    /// invisible outside the Today panel, so the file could not answer «سررسید پیش‌پرداخت کی است».</summary>
    DateOnly? DownPaymentDueDate,
    /// <summary>Same test as FinalizationReadinessErrorAsync and BuildDeferredDownPaymentsAsync:
    /// a Payment row with InstallmentIdHint == policy.Id, Method = پیش‌پرداخت, not deleted.</summary>
    bool DownPaymentReceived,
    string? MarketerFullName,
    IReadOnlyList<PolicyInstallmentDto> Installments,
    IReadOnlyList<PolicyEndorsementDto> Endorsements,
    IReadOnlyList<PolicyCommissionRowDto> Commissions,
    IReadOnlyList<TimelineEntryDto> Timeline);

public sealed record PolicyInstallmentDto(
    Guid Id, int SeqNo, DateOnly DueDate, DateOnly SettlementDeadline, decimal Amount, decimal PaidAmount, decimal Balance, string Status, bool IsManuallyEdited, DateOnly? PaidOn = null);

public sealed record PolicyEndorsementDto(
    Guid Id, string EndorsementNo, string Type, DateOnly IssueDate, decimal PremiumDelta, decimal ServiceFeeDelta, string? Description);

public sealed record PolicyCommissionRowDto(
    Guid Id, int? InstallmentSeqNo, decimal Amount, string Status, DateTimeOffset? EligibleAt, DateTimeOffset? PaidAt);

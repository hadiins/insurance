namespace Aqsat.Api.Contracts;

public sealed record PendingSchedulePolicyDto(
    Guid PolicyId, string PolicyNumber, string CustomerFullName, string ContractName, decimal TotalReceivable);

public sealed record ScheduleRequest(decimal DownPayment, int InstallmentCount, DateOnly? DownPaymentDueDate = null);

public sealed record InstallmentDto(int SeqNo, DateOnly DueDate, decimal Amount);

public sealed record ScheduleResultDto(Guid PolicyId, bool ExceedsMaxInstallments, IReadOnlyList<InstallmentDto> Installments);

/// <summary>Dry-run for the issuance wizard's step 3: the numbers come from the form because the
/// policy does not exist yet. Same validation and math as POST /{id}/schedule, no writes.</summary>
public sealed record SchedulePreviewRequest(
    decimal NetPremium, decimal Levies, decimal ServiceFee,
    DateOnly StartDate, DateOnly EndDate, decimal DownPayment, int InstallmentCount);

public sealed record SchedulePreviewDto(
    bool ExceedsMaxInstallments,
    decimal TotalReceivable,
    decimal DownPayment,
    decimal TotalInstallments,
    IReadOnlyList<InstallmentDto> Installments);

public sealed record BatchScheduleItem(Guid PolicyId, decimal DownPayment, int InstallmentCount);

public sealed record BatchScheduleResultDto(Guid PolicyId, ScheduleResultDto? Result, string? Error);

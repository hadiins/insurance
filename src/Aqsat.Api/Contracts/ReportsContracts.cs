namespace Aqsat.Api.Contracts;

public sealed record PnlBreakdownRow(
    string GroupKey, string GroupLabel,
    decimal AgencyCommissionIncome, decimal ServiceFeeIncome, decimal MarketerCommissionExpense, decimal DefaultWriteOffExpense,
    decimal TotalIncome, decimal TotalExpense, decimal NetProfit, decimal OperatingExpense = 0);

public sealed record PnlResultDto(
    decimal AgencyCommissionIncome, decimal ServiceFeeIncome, decimal MarketerCommissionExpense, decimal DefaultWriteOffExpense,
    decimal TotalIncome, decimal TotalExpense, decimal NetProfit,
    IReadOnlyList<PnlBreakdownRow> ByLine, IReadOnlyList<PnlBreakdownRow> ByMarketer, IReadOnlyList<PnlBreakdownRow> ByMonth,
    decimal OperatingExpense = 0, decimal MarketerCommissionPaid = 0);

/// <summary>Aging of open installments by days past due — the standard collections tool. Buckets
/// hold the remaining Balance, never the original Amount. ProvisionedAmount (ذخیره‌شده) is the
/// laddered allowance already expensed in the P&amp;L, so TotalOpen − ProvisionedAmount is the
/// receivable still to be collected.</summary>
public sealed record AgingReportRow(
    Guid CustomerId, string CustomerFullName, string? CustomerMobile,
    int OpenCount, decimal CurrentAmount, decimal Overdue1To30, decimal Overdue31To60, decimal Overdue60Plus,
    decimal TotalOpen, DateOnly? OldestOverdueDueDate, decimal ProvisionedAmount,
    /// <summary>بخشی از جمع بدهی که از مطالبهٔ ابطال بیمه‌نامه آمده است (در ذخیرهٔ سود و زیان لحاظ نمی‌شود).</summary>
    decimal ReceivableOpen = 0m);

public sealed record AgingReportDto(
    decimal TotalCurrentAmount, decimal TotalOverdue1To30, decimal TotalOverdue31To60, decimal TotalOverdue60Plus,
    decimal TotalOpen, IReadOnlyList<AgingReportRow> Rows, decimal TotalProvisioned);

/// <summary>docs/TASKS.md Task 18 — filtered, server-side-paged collections report. Reads only
/// indexed columns on Installment (AgencyId, Status, SettlementDeadline) — no heavy join on live
/// operational tables (CLAUDE.md's explicit warning).</summary>
public sealed record CollectionsReportRow(
    string PolicyNumber, string CustomerFullName, string InsuranceLineNameFa, int SeqNo,
    DateOnly DueDate, DateOnly SettlementDeadline, decimal Amount, decimal PaidAmount, decimal Balance, string Status);

public sealed record CollectionsReportPageDto(int TotalCount, IReadOnlyList<CollectionsReportRow> Rows);

public sealed record CollectionsSummaryDto(
    int TotalCount, decimal TotalDue, decimal TotalCollected,
    int SettledOnTimeCount, int SettledLateCount, int OpenCount, int WrittenOffCount,
    decimal OnTimeRate, decimal DefaultRate);

namespace Aqsat.Api.Contracts;

/// <summary>One promised down payment — received or not. Overdue is only meaningful when the
/// payment is still outstanding (a received promise is never overdue).</summary>
public sealed record DeferredDownPaymentRowDto(
    Guid PolicyId,
    string PolicyNumber,
    string CustomerFullName,
    string? CustomerMobile,
    decimal Amount,
    DateOnly DueDate,
    bool Received,
    bool Overdue);

/// <summary>«گزارش پیش‌پرداخت‌ها» — the promised-date view of down payments (owner decision
/// 2026-11-02): every policy carrying a DownPaymentDueDate, its receipt state, and totals for the
/// outstanding part. P&amp;L-style arithmetic over rows the system already holds — nothing recorded.</summary>
public sealed record DeferredDownPaymentReportDto(
    int TotalCount,
    int UnreceivedCount,
    int OverdueCount,
    decimal UnreceivedAmount,
    decimal OverdueAmount,
    IReadOnlyList<DeferredDownPaymentRowDto> Rows);

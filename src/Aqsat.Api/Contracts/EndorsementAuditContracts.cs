namespace Aqsat.Api.Contracts;

/// <summary>
/// گزارش فقط‌خواندنی «الحاقیه‌های نقدی» — every non-installment policy that carries at least one
/// endorsement. Cash policies have no schedule to re-open, so an endorsement that raises the total
/// turns a fully-paid policy into a debtor without anything visibly changing on the file, and the
/// single full-policy commission slice keeps the OLD premium base. This report exists to make both
/// silent problems visible before any money rule is changed; it never writes.
/// </summary>
public sealed record EndorsementAuditRowDto(
    Guid PolicyId,
    string PolicyNumber,
    string CustomerFullName,
    DateOnly IssueDate,
    string Status,
    decimal PolicyTotal,
    decimal Collected,
    /// <summary>Receipts explicitly linked to an endorsement (<see cref="Aqsat.Domain.Payment.EndorsementId"/>)
    /// — the part of <see cref="Collected"/> that is already tied to a document, not just money in.</summary>
    decimal EndorsementCollected,
    decimal Outstanding,
    decimal CustomerCredit,
    int EndorsementCount,
    decimal PremiumDelta,
    decimal ServiceFeeDelta,
    decimal LeviesDelta,
    decimal CollectibleTotal,
    int MissingCollectibleCount,
    decimal RecordedCommission,
    /// <summary>The released (Payable) part of the recorded commission — proportional to what has
    /// been collected, so it can be smaller than <see cref="RecordedCommission"/>.</summary>
    decimal ReleasedCommission,
    decimal? ExpectedCommission,
    decimal CommissionGap,
    IReadOnlyList<string> Flags,
    /// <summary>The documents behind the row, each with what it made collectible and what is still
    /// open — this is what lets the receipt form pick a document without a second request.</summary>
    IReadOnlyList<EndorsementAuditLineDto> Endorsements);

public sealed record EndorsementAuditLineDto(
    Guid Id,
    string EndorsementNo,
    string Type,
    decimal Collectible,
    decimal Collected,
    decimal Remaining);

public sealed record EndorsementAuditReportDto(
    int PolicyCount,
    int DebtorCount,
    decimal DebtorAmount,
    int CreditCount,
    decimal CreditAmount,
    int CommissionGapCount,
    decimal CommissionGapAmount,
    int MissingCollectibleCount,
    IReadOnlyList<EndorsementAuditRowDto> Rows);

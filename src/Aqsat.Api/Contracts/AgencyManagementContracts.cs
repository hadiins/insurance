namespace Aqsat.Api.Contracts;

public sealed record AgencyDto(Guid Id, string Code, string Name, string? Province, string? City, string? InsurerName, bool IsActive, int UserCount);

/// <summary>
/// Live verification-credit balance for the header chip (owner decision 2026-10-13, change 1).
/// <see cref="LastGrantQuantity"/> is the size of the most recent grant — the chip's color
/// denominator — and <see cref="EverGranted"/> is false for a brand-new agency that has never been
/// granted any, so the chip can show a locked «۰» rather than a misleading percentage.
/// </summary>
public sealed record AgencyCreditBalanceDto(int Balance, int LastGrantQuantity, bool EverGranted);

/// <summary>One row of the append-only credit ledger — a grant, a consumed inquiry, or a refund.</summary>
public sealed record AgencyCreditTransactionDto(
    long Id, string Kind, int Delta, int BalanceAfter, string? Note,
    Guid? PolicyId, Guid? CustomerId, Guid? GrantedByUserId, string OccurredAtUtc);

/// <summary>Balance + recent ledger rows for the agency's credit history view.</summary>
public sealed record AgencyCreditHistoryDto(int Balance, IReadOnlyList<AgencyCreditTransactionDto> Items);

/// <summary>Owner's grant (sale) of a block of credits to one agency. Quantity must be &gt; 0; the
/// controller validates and the money trail is recorded in SecurityEvents + the credit ledger.</summary>
public sealed record GrantAgencyCreditsRequest(int Quantity, string? Note);

/// <summary>Result of a grant — the agency's new balance after the credits landed.</summary>
public sealed record GrantAgencyCreditsResultDto(int Balance);


public sealed record CreateAgencyRequest(
    string Code, string Name, string? Province, string? City, string? InsurerName,
    string ManagerFullName, string ManagerMobile, string ManagerPassword, Guid? RoleId);

public sealed record CreateAgencyResultDto(AgencyDto Agency, string ManagerMobile, string RoleName);

public sealed record UpdateAgencyRequest(
    string Name, string? Province, string? City, string? InsurerName, bool IsActive,
    /// <summary>Owner-set per-agency verification boundary (owner decision 2026-10-13). Omitted
    /// (null) leaves the stored value untouched; a value SETS it; and to CLEAR it back to "unset"
    /// the caller sends <c>VerificationStartDateClear: true</c> (a plain null cannot distinguish
    /// "don't change" from "clear" in JSON). Gregorian, like every date in this system.</summary>
    DateOnly? VerificationStartDate = null,
    /// <summary>When true, clears VerificationStartDate back to null (unset = every installment
    /// policy subject to verification), ignoring VerificationStartDate.</summary>
    bool VerificationStartDateClear = false,
    /// <summary>Owner-controlled بله module gate (owner decision 2026-12-18) — always written
    /// (no "unset" state, unlike VerificationStartDate).</summary>
    bool BaleModuleEnabled = false);

/// <summary>Lifetime totals in one list row, read from the AgencyStatsDaily rollup — this is what
/// makes stat columns sortable across 60k agencies without touching any RLS-scoped table.</summary>
public sealed record AgencyListRowDto(
    Guid Id, string Code, string Name, string? Province, string? City, string? InsurerName,
    bool IsActive, int UserCount,
    int PoliciesTotal, int SmsSentTotal, int InquiryPaymentsTotal, int InquiryCallsTotal,
    decimal InquiryRevenueToman);

public sealed record AgencyListPageDto(int TotalCount, IReadOnlyList<AgencyListRowDto> Rows);

/// <summary>Distinct values the list filters offer — provinces come from the canonical
/// IranProvinces list so an empty province still appears as a selectable option source; cities
/// and insurers are the values actually in use.</summary>
public sealed record AgencyFilterOptionsDto(
    IReadOnlyList<string> Provinces, IReadOnlyList<string> Cities, IReadOnlyList<string> Insurers);

public sealed record AgencyPlatformSummaryDto(
    int TotalAgencies,
    int ActiveAgencies,
    int PoliciesTotal,
    int SmsSentTotal,
    decimal SmsCostToman,
    int InquiryPaymentsTotal,
    decimal InquiryRevenueToman,
    int InquiryCallsTotal,
    IReadOnlyList<AgencyProvinceStatDto> ByProvince);

public sealed record AgencyProvinceStatDto(
    string? Province,
    int AgencyCount,
    int PoliciesTotal,
    int SmsSentTotal,
    int InquiryPaymentsTotal,
    decimal InquiryRevenueToman);

public sealed record AgencyMonthlyTrendDto(int Year, int Month, int Policies, int Sms, int InquiryPayments, int InquiryCalls, decimal InquiryRevenueToman);

/// <summary>پروندهٔ نمایندگی — identity plus live totals computed inside the agency's RLS scope,
/// so the numbers are exact even mid-day between rollup runs.</summary>
public sealed record AgencyProfileDto(
    Guid Id, string Code, string Name, string? Province, string? City, string? InsurerName,
    bool IsActive, string? AgencyCode, int UserCount,
    int PoliciesIssuedTotal, int PoliciesThisMonth,
    int SmsSentTotal, decimal SmsCostToman,
    int InquiryPaymentsTotal, decimal InquiryRevenueToman,
    int InquiryCallsTotal, decimal InquiryCallCostToman,
    IReadOnlyList<AgencyMonthlyTrendDto> MonthlyTrend,
    /// <summary>Owner-set per-agency verification boundary (owner decision 2026-10-13). Null =
    /// unset (every installment policy subject to verification). Installment policies dated before
    /// BOTH IssueDate and StartDate skip verification. Gregorian; UI shows it Jalali.</summary>
    DateOnly? VerificationStartDate = null,
    /// <summary>Owner-controlled بله module gate (owner decision 2026-12-18) — whether this agency
    /// is allowed to turn its own Bale integration on. False until the owner sells/enables it.</summary>
    bool BaleModuleEnabled = false);

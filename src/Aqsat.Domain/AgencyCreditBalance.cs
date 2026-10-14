namespace Aqsat.Domain;

/// <summary>
/// Per-agency balance of verification credits (اعتبار اعتبارسنجی) — owner decision 2026-10-13,
/// change 1. Instead of routing the customer's inquiry fee through a payment gateway the platform
/// owner does not yet hold, each agency BUYS a block of credits up front (e.g. 100 for ~3,000,000
/// تومان) and each real api.ir credit inquiry consumes exactly one. The agency collects the
/// per-inquiry fee from its customer manually/offline into its own pocket — money never moves
/// through the platform.
///
/// 1:1 extension of Organization, keyed directly on OrganizationId like OrgSettings/RiskSettings —
/// deliberately NOT AgencyId-keyed, so it stays outside the RLS security policy: the PLATFORM OWNER
/// grants credits to any agency (a cross-agency write an agency session could never do), and an
/// agency reads only its own row through OrganizationId. One row per agency, created on first grant
/// (a fresh agency has no row and therefore zero credits — locked until the owner grants some).
/// </summary>
public class AgencyCreditBalance
{
    public Guid OrganizationId { get; set; }
    public Organization Organization { get; set; } = default!;

    /// <summary>Credits currently available. Never negative — consumption is an atomic
    /// <c>UPDATE ... SET Balance = Balance - 1 WHERE Balance &gt; 0</c>, so two concurrent inquiries
    /// cannot overdraw the pool (the loser's UPDATE matches zero rows and is refused).</summary>
    public int Balance { get; set; }

    /// <summary>Optimistic-concurrency token (mirrors OrgSettings/RiskSettings RowVersion) so the
    /// owner's grant and a concurrent consumption never silently clobber each other.</summary>
    public byte[] RowVersion { get; set; } = default!;

    public DateTimeOffset UpdatedAtUtc { get; set; }
}

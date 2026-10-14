using Aqsat.Domain.Common;

namespace Aqsat.Domain;

/// <summary>Kind of a credit-ledger movement — the audit trail behind <see cref="AgencyCreditBalance"/>.</summary>
public enum AgencyCreditTransactionKind
{
    /// <summary>The platform owner granted (sold) a block of credits to the agency — Delta is positive.</summary>
    Grant = 1,
    /// <summary>One real api.ir credit inquiry consumed a credit — Delta is -1.</summary>
    Consume = 2,
    /// <summary>The owner refunded credits (e.g. a failed inquiry that should not have charged) — Delta is positive.</summary>
    Refund = 3,
}

/// <summary>
/// Append-only ledger of every movement in an agency's <see cref="AgencyCreditBalance"/> — the audit
/// trail for money the owner collected selling credits (owner decision 2026-10-13, change 1). One
/// row per grant, per consumed inquiry, per refund; never updated after insert.
///
/// Keyed on OrganizationId like the balance itself — deliberately NOT AgencyId-keyed, so it stays
/// outside RLS: the owner grants across every agency, and an agency reads only its own rows by
/// OrganizationId. BalanceAfter snapshots the running balance at the moment of the movement so the
/// history reads as a true statement without recomputing, exactly like the balance it describes.
/// </summary>
public class AgencyCreditTransaction : SoftDeletableEntity
{
    public Guid OrganizationId { get; set; }

    public AgencyCreditTransactionKind Kind { get; set; }

    /// <summary>Signed change to the balance: positive for Grant/Refund, -1 for Consume.</summary>
    public int Delta { get; set; }

    /// <summary>The agency's balance immediately AFTER this movement was applied.</summary>
    public int BalanceAfter { get; set; }

    /// <summary>Human-readable Persian note — for a grant, what the owner typed (e.g. «خرید ۱۰۰ اعتبار»);
    /// for a consume, the customer/policy it verified.</summary>
    public string? Note { get; set; }

    /// <summary>The policy whose verification consumed this credit (Consume only; null for Grant/Refund).</summary>
    public Guid? PolicyId { get; set; }

    /// <summary>The customer whose inquiry consumed this credit (Consume only; null for Grant/Refund).</summary>
    public Guid? CustomerId { get; set; }

    /// <summary>The platform-owner user who granted/refunded (Grant/Refund only; null for Consume, which
    /// is system-driven).</summary>
    public Guid? GrantedByUserId { get; set; }

    public DateTimeOffset OccurredAtUtc { get; set; }
}

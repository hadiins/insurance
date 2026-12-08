using Aqsat.Domain.Common;

namespace Aqsat.Domain;

/// <summary>
/// ذخیرهٔ پله‌ای مطالبات مشکوک‌الوصول — one rung of the allowance ladder: from
/// <see cref="MinDaysOverdue"/> days past the installment's SettlementDeadline, the agency
/// provisions a cumulative <see cref="Percent"/> of the balance still outstanding at that moment
/// (the recognized slices are the differences between rungs, so a rung can never credit back).
///
/// Versioned exactly like <see cref="VatRate"/>: a ladder change inserts a new version with a
/// later EffectiveFrom, never edits the old one, so a closed month's provision can never move.
/// The version in force on an installment's SettlementDeadline governs that installment's whole
/// life — the policy that was in place when it defaulted, which is the only defensible rule.
///
/// Agency-wide, like the write-off threshold it replaces: the recovery experience belongs to the
/// office, not to a coverage type. No rows configured → the classic single 100% step at
/// OrgSettings.DefaultWriteOffDays, so nothing changes until the agency configures a ladder.
/// </summary>
public class AllowanceTier : AgencyOwnedEntity
{
    /// <summary>از چند روز پس از مهلت وصول — days past SettlementDeadline from which this
    /// cumulative percent applies.</summary>
    public int MinDaysOverdue { get; set; }

    /// <summary>درصد ذخیرهٔ تجمعی — total provisioned percent from this rung onward, 0..100.
    /// Cumulative (not incremental), so two rungs can never double-book the same portion.</summary>
    public decimal Percent { get; set; }

    /// <summary>از تاریخ — this ladder version is in force for installments that defaulted
    /// (SettlementDeadline) on/after this day.</summary>
    public DateOnly EffectiveFrom { get; set; }
}

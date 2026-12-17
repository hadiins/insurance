using Aqsat.Domain.Common;
using Aqsat.Domain.Enums;

namespace Aqsat.Domain;

/// <summary>
/// الحاقیه — schema only in Phase 1 (docs/PHASE-1-SPEC.md §2.6); management UI is a later phase.
/// When AffectsInstallments is set, unsettled installments are recalculated and commission is
/// recalculated on the new base for future installments only — settled installments are never
/// touched. Description is about the endorsement, never about a person (CLAUDE.md rule 8).
/// </summary>
public class Endorsement : AgencyOwnedEntity, IAuditableEntity
{
    public Guid PolicyId { get; set; }
    public Policy Policy { get; set; } = default!;

    public string EndorsementNo { get; set; } = default!;
    public string Type { get; set; } = default!;
    public DateOnly IssueDate { get; set; }

    /// <summary>Can be negative.</summary>
    public decimal PremiumDelta { get; set; }
    public decimal ServiceFeeDelta { get; set; }

    /// <summary>عوارض قانونی — the statutory part of the premium. Kept as its own delta because
    /// levies are part of what the customer owes but never part of the commission base
    /// (Policy.Levies); folding them into PremiumDelta would silently raise every marketer's
    /// commission on an endorsement that only changed the levy.</summary>
    public decimal LeviesDelta { get; set; }

    /// <summary>
    /// مبلغ قابل دریافت این الحاقیه — the gross the customer owes <em>because of</em> this
    /// endorsement: PremiumDelta + ServiceFeeDelta + LeviesDelta + the VAT movement those cause.
    /// Not TotalReceivable (that belongs to the policy) and not NetPremium (that is the commission
    /// base and excludes service fee and levies). Null means "recorded before this column existed":
    /// the endorsement receipt cap cannot be checked for such a row, so the audit report lists it
    /// instead of guessing a number from today's policy total.
    /// </summary>
    public decimal? CollectibleAmount { get; set; }

    /// <summary>
    /// CancelPolicy only: مبلغ برگشتی به مشتری که بیمه‌گر تأیید کرده و اپراتور دستی وارد کرده است.
    /// Null for every other endorsement type. The insurance refund formula differs by line and by
    /// insurer, so the server never derives this from the policy's premium numbers.
    /// </summary>
    public decimal? RefundAmount { get; set; }

    /// <summary>
    /// CancelPolicy only: تاریخی که برگشت پول واقعاً انجام شده است. Null for every other type.
    /// Stored separately from <see cref="IssueDate"/> (the document date) so the refund cash event
    /// can be found in the cash book after the endorsement.
    /// </summary>
    public DateOnly? RefundPaidOn { get; set; }

    /// <summary>CancelPolicy only: when the operator reopened the policy and reversed this
    /// cancellation endorsement. Null while it is the active cancellation. The row itself is kept
    /// as history (rule 7: no hard delete).</summary>
    public DateTimeOffset? ReversedAt { get; set; }

    public bool AffectsInstallments { get; set; }

    public string? Description { get; set; }

    Guid IAuditableEntity.PolicyId => PolicyId;

    string IAuditableEntity.DescribeChange(AuditAction action) => action switch
    {
        AuditAction.Created =>
            $"ثبت الحاقیهٔ {EndorsementNo} ({Type}) — تغییر حق بیمه {PremiumDelta:+#,0;-#,0;0}"
            + $" / کارمزد {ServiceFeeDelta:+#,0;-#,0;0} / عوارض {LeviesDelta:+#,0;-#,0;0}",
        AuditAction.Updated => $"ویرایش الحاقیهٔ {EndorsementNo}",
        _ => $"تغییر الحاقیهٔ {EndorsementNo}",
    };
}

using Aqsat.Domain.Common;
using Aqsat.Domain.Enums;

namespace Aqsat.Domain;

/// <summary>
/// مطالبه از مشتری — an open debt that survives a policy cancellation. When a policy is cancelled
/// the insurer keeps the premium for the coverage that already elapsed and the agency has paid
/// that share; the customer owes it minus whatever was actually collected. Without this row that
/// debt would vanish from the books once the policy is cancelled. One row per cancelled policy
/// (created by the cancellation paths), shown in the customer file and the aging (debtors)
/// report until it is cancelled on reopen.
/// </summary>
public class CustomerReceivable : AgencyOwnedEntity, IAuditableEntity
{
    public Guid CustomerId { get; set; }
    public Customer Customer { get; set; } = default!;

    public Guid PolicyId { get; set; }
    public Policy Policy { get; set; } = default!;

    public decimal Amount { get; set; }

    /// <summary>Total received against the claim. Partial receipts keep this below Amount and the
    /// status PartiallyPaid; the claim settles (Settled) only when PaidAmount reaches Amount.</summary>
    public decimal PaidAmount { get; set; }

    /// <summary>The date the claim was fully settled — set once, when the last receipt arrives.</summary>
    public DateOnly? SettledOn { get; set; }

    /// <summary>The date the debt arose (the cancellation date); aging buckets count from here.</summary>
    public DateOnly IssuedOn { get; set; }

    public CustomerReceivableStatus Status { get; set; } = CustomerReceivableStatus.Open;

    /// <summary>The still-owed balance — computed, never stored. Follows rule 21 in spirit: the
    /// claim stays open (partially paid) until this reaches zero.</summary>
    public decimal Remaining => Math.Max(0m, Amount - PaidAmount);

    Guid IAuditableEntity.PolicyId => PolicyId;

    string IAuditableEntity.DescribeChange(AuditAction action) => action switch
    {
        AuditAction.Created => $"ثبت مطالبه از مشتری بابت ابطال بیمه‌نامه: {Amount:#,0} تومان",
        AuditAction.Updated => Status switch
        {
            CustomerReceivableStatus.Settled => $"تسویهٔ کامل مطالبهٔ مشتری: {PaidAmount:#,0} تومان",
            CustomerReceivableStatus.PartiallyPaid => $"دریافت بخشی از مطالبهٔ مشتری: {PaidAmount:#,0} از {Amount:#,0} تومان",
            CustomerReceivableStatus.Cancelled => "لغو مطالبهٔ مشتری به‌دنبال برگشت از ابطال بیمه‌نامه",
            _ => "تغییر مطالبهٔ مشتری",
        },
        _ => "تغییر مطالبهٔ مشتری",
    };
}

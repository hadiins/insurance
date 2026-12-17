using Aqsat.Domain.Common;
using Aqsat.Domain.Enums;

namespace Aqsat.Domain;

/// <summary>
/// A payment is its own entity, never a field on an installment — one payment may span several
/// installments, one installment may take several payments (allocations). Idempotent: a client
/// supplies <see cref="ClientRequestId"/> per submission and a unique index on
/// (AgencyId, ClientRequestId) treats a resubmission as success.
///
/// The dedupe key deliberately does NOT include Amount: two legitimate cash payments of the same
/// sum on the same day for the same installment are a normal occurrence, and a unique index on
/// (InstallmentIdHint, PaidOn, Amount) silently discarded the second one.
/// </summary>
public class Payment : AgencyOwnedEntity
{
    public Guid CustomerId { get; set; }
    public Customer Customer { get; set; } = default!;

    /// <summary>The installment the agent intended this payment for — used only for the dedupe
    /// index; actual distribution lives in PaymentAllocation.</summary>
    public Guid InstallmentIdHint { get; set; }

    /// <summary>
    /// الحاقیه‌ای که این دریافت بابت آن ثبت شده است — null means an ordinary policy/installment
    /// receipt. Exists so the endorsement's receivable cap is a stored relationship, not a guess from
    /// dates: the sum of receipts carrying this id is what has been collected against that document.
    /// </summary>
    public Guid? EndorsementId { get; set; }
    public Endorsement? Endorsement { get; set; }

    /// <summary>مطالبه از مشتری — the cancellation debt this receipt settles. Mirror of
    /// <see cref="EndorsementId"/>: the stored relationship is what makes the remaining amount a
    /// computed fact (Amount − sum of receipts) rather than a guess. Receipts that settle a claim
    /// carry no PaymentAllocation rows; they are not collected against any live installment.</summary>
    public Guid? CustomerReceivableId { get; set; }
    public CustomerReceivable? CustomerReceivable { get; set; }

    /// <summary>Client-supplied idempotency key for this submission. Retries and double-clicks
    /// reuse it; one submission that happens to match an earlier payment does not.</summary>
    public Guid? ClientRequestId { get; set; }

    public decimal Amount { get; set; }
    public DateOnly PaidOn { get; set; }
    public string Method { get; set; } = default!;
    public string? ReferenceNo { get; set; }

    /// <summary>Free text about this receipt/transfer — describes the payment action, never the
    /// person (CLAUDE.md rule 8). Optional.</summary>
    public string? Note { get; set; }

    /// <summary>Structured counterpart of <see cref="Method"/> — the free-text column stays for
    /// display/compat, this drives which of CashBoxId/BankAccountId applies and the receipts
    /// report's breakdown.</summary>
    public PaymentMethod MethodType { get; set; }
    public Guid? CashBoxId { get; set; }
    public CashBox? CashBox { get; set; }
    public Guid? BankAccountId { get; set; }
    public BankAccount? BankAccount { get; set; }

    public Guid RecordedByUserId { get; set; }

    public ICollection<PaymentAllocation> Allocations { get; set; } = new List<PaymentAllocation>();
}

namespace Aqsat.Domain.Enums;

/// <summary>Lifecycle of a customer receivable (مطالبه از مشتری) created when a policy is cancelled.</summary>
public enum CustomerReceivableStatus : byte
{
    Open = 1,

    /// <summary>The cancellation that created this claim was undone (reopen) — no longer owed.</summary>
    Cancelled = 2,

    /// <summary>Some of the claim has been received but the balance is still owed — partial
    /// receipt keeps the row visible in the customer file and the aging report (rule 22).</summary>
    PartiallyPaid = 3,

    /// <summary>The full claim has been received (PaidAmount == Amount); no longer owed.</summary>
    Settled = 4,
}

namespace Aqsat.Domain.Enums;

/// <summary>Lifecycle of a customer receivable (مطالبه از مشتری) created when a policy is cancelled.</summary>
public enum CustomerReceivableStatus : byte
{
    Open = 1,

    /// <summary>The cancellation that created this claim was undone (reopen) — no longer owed.</summary>
    Cancelled = 2,
}

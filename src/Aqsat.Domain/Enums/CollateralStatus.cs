namespace Aqsat.Domain.Enums;

public enum CollateralStatus : byte
{
    Held = 1,
    AtBank = 2,
    Cleared = 3,
    Bounced = 4,

    /// <summary>عودت به مشتری — the agency handed the cheque back (wrong amount, replaced by cash,
    /// cancelled deal). Distinct from Bounced on purpose: Bounced means the BANK refused it, Returned
    /// means the AGENCY gave it back, and an agency owner has to be able to tell those apart when
    /// auditing why a payment disappeared. Terminal, and it unwinds the payment it backed exactly as
    /// a bounce does — the customer physically holds the cheque again, so the money is not settled.</summary>
    Returned = 5,
}

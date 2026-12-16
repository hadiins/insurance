namespace Aqsat.Application.Commission;

/// <summary>
/// Commission follows the money (owner decision): a slice becomes Payable in proportion to what
/// has actually been collected, not all at once when the document is fully paid. Kept as a pure
/// function so the receipt endpoint, the reversal path and the report answer the same question the
/// same way — and so the rule is testable without a database.
///
/// Whole tomans, AwayFromZero, matching every other money path. The result never exceeds the slice
/// amount and never goes negative: a receipt that does not cover the document releases a part, a
/// document that is fully collected releases the whole slice, and an over-collection (customer
/// credit) releases no more than the slice.
/// </summary>
public static class CommissionRelease
{
    public static decimal Released(decimal amount, decimal totalCollectible, decimal collected)
    {
        if (amount <= 0m || totalCollectible <= 0m || collected <= 0m)
        {
            return 0m;
        }

        if (collected >= totalCollectible)
        {
            return amount;
        }

        var released = Math.Round(amount * collected / totalCollectible, 0, MidpointRounding.AwayFromZero);
        return Math.Clamp(released, 0m, amount);
    }

    /// <summary>Commission the current premium deserves at a locked rate. Never negative.</summary>
    public static decimal Expected(decimal netPremium, decimal ratePercent) =>
        Math.Max(0m, Math.Round(netPremium * ratePercent / 100m, 0, MidpointRounding.AwayFromZero));
}

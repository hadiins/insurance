namespace Aqsat.Application.Common;

/// <summary>
/// مالیات بر ارزش افزوده on the agency's own service fee (کارمزد خدمات) — the tax the agency
/// collects from the customer on behalf of the state and must remit through سامانه مؤدیان. It is
/// never income for the agency and never part of the marketer commission base.
///
/// The rate is always the dated row effective at the policy's issue date (VatRate) — a percentage
/// hardcoded here would be wrong for every policy issued under a different rate (9% before 1400,
/// 10% since, and whatever the next budget law sets).
/// </summary>
public static class VatCalculator
{
    /// <summary>The VAT amount in whole toman (the money columns are decimal(18,0)), rounded away
    /// from zero so a 500-rial remainder on the tax never silently disappears. No rate configured
    /// → zero: VAT is opt-in and every existing policy's numbers stay untouched.</summary>
    public static decimal Amount(decimal serviceFee, decimal? ratePercent)
    {
        if (ratePercent is not { } pct)
        {
            return 0m;
        }

        if (pct < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ratePercent), "نرخ مالیات بر ارزش افزوده نمی‌تواند منفی باشد.");
        }

        return Math.Round(serviceFee * pct / 100m, 0, MidpointRounding.AwayFromZero);
    }
}

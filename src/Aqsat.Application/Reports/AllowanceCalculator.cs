namespace Aqsat.Application.Reports;

/// <summary>One rung of the allowance ladder, in the shape the settings endpoint returns and the
/// reports read: <see cref="Percent"/> is cumulative, and <see cref="EffectiveFrom"/> identifies
/// the ladder version the rung belongs to.</summary>
public sealed record AllowanceTierStep(int MinDaysOverdue, decimal Percent, DateOnly EffectiveFrom)
{
    /// <summary>The classic rule — 100% once the recovery window elapsed. Used when the agency has
    /// configured no ladder, so the numbers stay exactly what they were before.</summary>
    public static AllowanceTierStep Default(int thresholdDays) =>
        new(thresholdDays, 100m, DateOnly.MinValue);
}

/// <summary>
/// docs/PHASE-1-SPEC.md §3.6 — «ذخیرهٔ پل‌های مطالبات مشکوک‌الوصول». Provisions a defaulted
/// installment in steps (e.g. 10% at 30 days, 30% at 60, 50% at 90, 100% at 120) instead of one
/// full write-off, so the P&amp;L shows the expense year by year, as the recovery actually
/// happens — and the receivable stays open in the aging report (as a provision, not a write-off)
/// so collections keep chasing it.
///
/// Both rules that make a closed period immutable live here:
///  1. the ladder version is chosen by the installment's SettlementDeadline (the policy in force
///     when it defaulted), so a later ladder change cannot rewrite an earlier month;
///  2. each slice uses the balance outstanding <em>at its own recognition date</em> (Amount minus
///     the allocations paid up to that day), so a payment made after a slice never erases it —
///     the earlier expense was real and stays.
///
/// No ladder configured → a single 100% rung at <c>thresholdDays</c>, the exact old behavior.
/// </summary>
public static class AllowanceCalculator
{
    public const decimal FullPercent = 100m;

    /// <summary>The rungs in force for an installment whose SettlementDeadline is this day. A
    /// ladder version is the set of rows sharing one EffectiveFrom; the version with the greatest
    /// EffectiveFrom on/before the deadline wins. When no version was in force yet at that
    /// deadline (or no ladder is configured at all) the classic single 100% rung at
    /// <c>thresholdDays</c> still governs — so recording a future ladder never retroactively
    /// re-provisions defaults from before it, and never silently zeroes them either.</summary>
    public static IReadOnlyList<AllowanceTierStep> LadderAt(
        IReadOnlyList<AllowanceTierStep> tiers, DateOnly settlementDeadline, int defaultThresholdDays)
    {
        if (tiers.Count == 0)
        {
            return [AllowanceTierStep.Default(defaultThresholdDays)];
        }

        DateOnly? version = null;
        foreach (var tier in tiers)
        {
            if (tier.EffectiveFrom <= settlementDeadline && (version is null || tier.EffectiveFrom > version))
            {
                version = tier.EffectiveFrom;
            }
        }

        if (version is null)
        {
            return [AllowanceTierStep.Default(defaultThresholdDays)];
        }

        return tiers
            .Where(t => t.EffectiveFrom == version.Value)
            .OrderBy(t => t.MinDaysOverdue)
            .ToList();
    }

    /// <summary>The provision slices recognized inside [from, to] for one installment: each slice
    /// carries its own recognition date, so the Jalali-month breakdown files it in the month the
    /// expense actually happened — not the month the installment fell due.</summary>
    public static IReadOnlyList<(DateOnly Date, decimal Amount)> RecognizedIn(
        DateOnly settlementDeadline, decimal installmentAmount,
        IReadOnlyList<(DateOnly PaidOn, decimal Amount)> allocations,
        int defaultThresholdDays, IReadOnlyList<AllowanceTierStep> tiers,
        DateOnly from, DateOnly to)
    {
        if (installmentAmount <= 0)
        {
            return [];
        }

        var ladder = LadderAt(tiers, settlementDeadline, defaultThresholdDays);

        var result = new List<(DateOnly, decimal)>();
        var previousPercent = 0m;
        foreach (var rung in ladder)
        {
            // Defensive clamp: the endpoint rejects a non-increasing ladder, but a hand-edited row
            // must never credit a provision back, and 100% is the ceiling of what can be owed.
            var percent = rung.Percent < 0 ? 0m : rung.Percent > FullPercent ? FullPercent : rung.Percent;
            if (percent <= previousPercent)
            {
                continue;
            }

            var date = settlementDeadline.AddDays(rung.MinDaysOverdue);
            if (date >= from && date <= to)
            {
                var paidByThen = 0m;
                foreach (var allocation in allocations)
                {
                    if (allocation.PaidOn <= date)
                    {
                        paidByThen += allocation.Amount;
                    }
                }

                var balanceThen = Math.Max(installmentAmount - paidByThen, 0m);
                // Each slice is a money movement of its own (whole toman, half away from zero),
                // the same rounding rule as the rest of the ledger.
                var amount = Math.Round(
                    balanceThen * (percent - previousPercent) / FullPercent, 0, MidpointRounding.AwayFromZero);
                if (amount > 0)
                {
                    result.Add((date, amount));
                }
            }

            // Advance even when the slice rounds to 0 or falls outside the period: a later rung
            // then books only its own increment, never the skipped portion.
            previousPercent = percent;
        }

        return result;
    }

    /// <summary>Total provisioned on a date — the old slice of the aging report must reconcile
    /// with the cumulative P&amp;L expense, and this is the single place both read.</summary>
    public static decimal RecognizedAt(
        DateOnly settlementDeadline, decimal installmentAmount,
        IReadOnlyList<(DateOnly PaidOn, decimal Amount)> allocations,
        int defaultThresholdDays, IReadOnlyList<AllowanceTierStep> tiers, DateOnly on)
    {
        var total = 0m;
        foreach (var (_, amount) in RecognizedIn(
            settlementDeadline, installmentAmount, allocations, defaultThresholdDays, tiers,
            DateOnly.MinValue, on))
        {
            total += amount;
        }

        return total;
    }
}

using Aqsat.Application.Schedule;

namespace Aqsat.Application.Endorsements;

/// <summary>
/// The fixed endorsement-type codes stored in Endorsement.Type. Codes are ASCII so reports and
/// exports stay stable; the Persian labels live in the frontend, exactly like policy/installment
/// statuses. A free string was never the plan — two operators typing «افزایش» and «افزایش حق
/// بیمه» would make every type filter a guess.
/// </summary>
public static class EndorsementTypes
{
    public const string PremiumIncrease = "PremiumIncrease";
    public const string PremiumDecrease = "PremiumDecrease";
    public const string ServiceFeeIncrease = "ServiceFeeIncrease";
    public const string ServiceFeeDecrease = "ServiceFeeDecrease";
    public const string InformationCorrection = "InformationCorrection";
    public const string CancelPolicy = "CancelPolicy";

    public static readonly IReadOnlyList<string> All =
    [
        PremiumIncrease, PremiumDecrease, ServiceFeeIncrease, ServiceFeeDecrease,
        InformationCorrection, CancelPolicy,
    ];

    public static bool IsValid(string? type) =>
        type is not null && All.Contains(type, StringComparer.Ordinal);

    /// <summary>Used by the form to show/hide fields specific to policy cancellation.</summary>
    public static bool IsCancelPolicy(string type) =>
        string.Equals(type, CancelPolicy, StringComparison.Ordinal);

    /// <summary>A money-free endorsement: it may only be saved with all deltas at zero.</summary>
    public static bool IsInformationCorrection(string type) =>
        string.Equals(type, InformationCorrection, StringComparison.Ordinal);
}

/// <summary>
/// docs/PHASE-1-SPEC.md §2.6 — when an endorsement affects the schedule, every UNSETTLED
/// installment is recalculated; settled ones are history and never move. The distribution rule is
/// the issuance rule (InstallmentAmountCalculator): equal base per open installment, the rounding
/// remainder on the LAST one. The extra constraint unique to endorsements is the partial-payment
/// floor: an installment already carrying PaidAmount can never be reduced below it, so the excess
/// is pushed onto later installments that still have headroom.
/// </summary>
public static class EndorsementCalculator
{
    public const string TargetBelowPaymentsError =
        "مبلغ جدید از مجموع پرداخت‌شده‌های اقساط باز کمتر است.";

    public const string TargetTooSmallError =
        "مبلغ جدید برای توزیع بین اقساط باز بسیار کوچک است.";

    public const string NoOpenInstallmentsError =
        "همهٔ اقساط این بیمه‌نامه تسویه شده‌اند و قسط بازی برای توزیع مبلغ جدید وجود ندارد.";

    /// <summary>
    /// Splits <paramref name="target"/> (what the open installments must total after the
    /// endorsement) across <paramref name="paidAmounts"/>, in SeqNo order. Returns either the new
    /// amounts (same length/order) or a Persian error for the caller to surface as a 400.
    /// </summary>
    public static (IReadOnlyList<decimal>? Amounts, string? Error) Redistribute(
        decimal target, IReadOnlyList<decimal> paidAmounts)
    {
        if (paidAmounts.Count == 0)
        {
            return (null, NoOpenInstallmentsError);
        }

        if (target < 0)
        {
            return (null, TargetBelowPaymentsError);
        }

        var floorTotal = paidAmounts.Sum();
        if (target < floorTotal)
        {
            return (null, TargetBelowPaymentsError);
        }

        // Each open installment needs at least one toman: a zero-amount installment is not a real
        // schedule row and the file would show a settled/unpaid row that owes nothing.
        if (target < paidAmounts.Count)
        {
            return (null, TargetTooSmallError);
        }

        var count = paidAmounts.Count;
        var baseAmount = Math.Floor(target / count);
        var amounts = new List<decimal>(count);
        for (var i = 0; i < count - 1; i++)
        {
            amounts.Add(baseAmount);
        }

        amounts.Add(target - baseAmount * (count - 1));

        // Waterfall: raise any installment that fell below its already-paid floor and take the
        // difference from the latest installments that still sit above theirs. Walking backwards
        // keeps the earliest due dates untouched whenever possible.
        for (var i = 0; i < count; i++)
        {
            if (amounts[i] >= paidAmounts[i])
            {
                continue;
            }

            var deficit = paidAmounts[i] - amounts[i];
            amounts[i] = paidAmounts[i];

            for (var j = count - 1; j >= 0 && deficit > 0m; j--)
            {
                if (j == i)
                {
                    continue;
                }

                var headroom = amounts[j] - paidAmounts[j];
                if (headroom <= 0m)
                {
                    continue;
                }

                var take = Math.Min(headroom, deficit);
                amounts[j] -= take;
                deficit -= take;
            }

            if (deficit > 0m)
            {
                // The floors alone already exceed the target; the earlier sum check cannot catch it
                // when a single floor is above the equal share and every other installment is at
                // its own floor. Refuse rather than quietly break a settled promise.
                return (null, TargetBelowPaymentsError);
            }
        }

        return (amounts, null);
    }
}

/// <summary>
/// پیشنهاد برگشتی ابطال — the insurer keeps the premium for the coverage time that has
/// already elapsed and returns the rest, so a manual refund number can be checked before the
/// operator confirms it. This is a SUGGESTION for the form, never a payment rule: the stored
/// refund remains the operator's final (possibly edited) amount, capped at what was collected.
/// Elapsed time is counted in whole Jalali months between coverage start and cancellation; the
/// unused part is the remaining whole months of the policy term. Money is rounded to the toman —
/// the system's stored precision.
/// </summary>
public static class CancellationRefundCalculator
{
    /// <summary>Suggested refund for `totalReceivable` when coverage ran from `coverageStart`
    /// to `cancelDate` inside a term ending `coverageEnd`, and `collected` was taken from the
    /// customer. The suggestion never exceeds the collected amount and never goes below zero;
    /// a zero suggestion is returned as-is so the form can say "no refund at this date" instead
    /// of inventing money.
    /// </summary>
    public static (decimal SuggestedRefund, int ElapsedMonths, int TotalMonths, decimal ElapsedPremium) Suggest(
        decimal totalReceivable, decimal collected, DateOnly coverageStart, DateOnly coverageEnd, DateOnly cancelDate)
    {
        var totalMonths = WholePersianMonthsBetween(coverageStart, coverageEnd);
        // پوشش یک سال شمسی از ۱ فروردین تا ۱ فروردین سال بعد است؛ EndDate در داده ممکن است
        // یک روز قبل از سالگرد باشد (سیاست «یک سال از شروع»). نسبت ماه‌ها باید همان مدت
        // اسمی سیاست باشد، وگرنه شش ماه از یازده ماه، نزدیک نصفِ اشتباه می‌شود.
        if (totalMonths <= 0) totalMonths = 12;
        else if (coverageEnd < DueDateCalculator.AddPersianMonths(coverageStart, totalMonths + 1)
            && coverageEnd >= DueDateCalculator.AddPersianMonths(coverageStart, totalMonths))
        {
            // پوشش تا یک روز مانده به سالگرد بعدی یعنی ماه کاملِ در جریان هم پوشش بوده است.
            totalMonths++;
        }

        var elapsedMonths = WholePersianMonthsBetween(coverageStart, cancelDate);
        // ابطال در روز پایانی پوشش یعنی کل مدت پوشش سپری شده است؛ ماه آخر یک روز مانده به
        // سالگردش تمام می‌شود و نباید یک ماه برگشتیِ خیالی بسازد.
        if (cancelDate >= coverageEnd) elapsedMonths = totalMonths;
        elapsedMonths = Math.Clamp(elapsedMonths, 0, totalMonths);

        var elapsedPremium = Math.Round(totalReceivable * elapsedMonths / totalMonths, 0, MidpointRounding.AwayFromZero);
        // برگشتی فقط پولی است که مشتری برای مدت استفاده‌نشده داده است: اگر کامل پرداخت کرده
        // باشد، کل سهم استفاده‌نشده برمی‌گردد؛ اگر پرداخت ناقص باشد، فقط مازاد وصول‌شده بر
        // سهم مدت سپری‌شده برمی‌گردد و کمتر از صفر نمی‌شود.
        var suggested = Math.Max(0m, Math.Max(0m, collected) - elapsedPremium);

        return (suggested, elapsedMonths, totalMonths, elapsedPremium);
    }

    /// <summary>Whole Jalali months fully elapsed between two dates: the largest n with
    /// AddPersianMonths(from, n) &lt;= to. Partial months do not count — insurers settle by
    /// whole months of coverage — so a cancellation one day before the sixth month
    /// anniversary still counts five months.</summary>
    public static int WholePersianMonthsBetween(DateOnly from, DateOnly to)
    {
        if (to <= from) return 0;

        var months = 0;
        while (DueDateCalculator.AddPersianMonths(from, months + 1) <= to)
        {
            months++;
            if (months >= 600) break; // defensive bound: no policy term approaches this
        }

        return months;
    }
}

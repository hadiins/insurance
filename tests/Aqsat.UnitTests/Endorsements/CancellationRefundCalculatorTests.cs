using Aqsat.Application.Endorsements;

namespace Aqsat.UnitTests.Endorsements;

/// <summary>
/// پیشنهاد برگشتی ابطال: برگشتی = وصول‌شده منهای سهم مدت سپری‌شده، حداقل صفر.
/// پرداخت کامل: سهم استفاده‌نشده برمی‌گردد. پرداخت ناقص: فقط مازاد وصول‌شده بر
/// سهم مدت سپری‌شده برمی‌گردد. ماه‌ها شمسی و کامل‌اند — ماه نیمه‌کاره حساب نمی‌شود.
/// </summary>
public class CancellationRefundCalculatorTests
{
    private static readonly DateOnly Start = new(2026, 3, 21);   // ۱۴۰۵/۰۱/۰۱
    private static readonly DateOnly End = new(2027, 3, 20);    // یک سال شمسی بعد

    [Fact]
    public void Fully_paid_after_six_months_suggests_the_unused_half()
    {
        var cancel = new DateOnly(2026, 9, 23); // ۱۴۰۵/۰۷/۰۱ — شش ماه کامل شمسی

        var (suggested, elapsed, total, elapsedPremium) =
            CancellationRefundCalculator.Suggest(10_500_000m, 10_500_000m, Start, End, cancel);

        Assert.Equal(6, elapsed);
        Assert.Equal(12, total);
        Assert.Equal(5_250_000m, elapsedPremium);
        Assert.Equal(5_250_000m, suggested);
    }

    [Fact]
    public void Partially_paid_after_six_months_suggests_only_the_excess_over_the_elapsed_share()
    {
        // تست اقساطی واقعی: جمع ۱۰٬۵۰۰٬۰۰۰، فقط قسط اول ۲٬۶۲۵٬۰۰۰ وصول شده، ابطال پس از ۶ ماه.
        // سهم مدت سپری‌شده ۵٬۲۵۰٬۰۰۰ است و از وصول‌شده بیشتر است؛ برگشتی صفر می‌شود.
        var cancel = new DateOnly(2026, 9, 23);

        var (suggested, elapsed, total, elapsedPremium) =
            CancellationRefundCalculator.Suggest(10_500_000m, 2_625_000m, Start, End, cancel);

        Assert.Equal(6, elapsed);
        Assert.Equal(12, total);
        Assert.Equal(5_250_000m, elapsedPremium);
        Assert.Equal(0m, suggested);
    }

    [Fact]
    public void Partially_paid_but_ahead_of_the_elapsed_share_suggests_the_difference()
    {
        var cancel = new DateOnly(2026, 4, 21); // یک ماه کامل

        var (suggested, elapsed, total, elapsedPremium) =
            CancellationRefundCalculator.Suggest(10_000_000m, 2_000_000m, Start, End, cancel);

        Assert.Equal(1, elapsed);
        Assert.Equal(12, total);
        Assert.Equal(833_333m, elapsedPremium);
        // مشتری ۲٬۰۰۰٬۰۰۰ داده و سهم یک ماه ۸۳۳٬۳۳۳ است؛ مازاد پیشنهاد می‌شود.
        Assert.Equal(1_166_667m, suggested);
    }

    [Fact]
    public void A_partial_month_does_not_count()
    {
        // یک روز قبل از سالگرد شش‌ماهگی: هنوز پنج ماه کامل شمسی سپری شده است.
        var cancel = new DateOnly(2026, 9, 22);

        var (suggested, elapsed, total, _) =
            CancellationRefundCalculator.Suggest(12_000_000m, 12_000_000m, Start, End, cancel);

        Assert.Equal(5, elapsed);
        Assert.Equal(12, total);
        Assert.Equal(7_000_000m, suggested);
    }

    [Fact]
    public void A_full_year_ending_on_the_anniversary_counts_twelve_months()
    {
        var end = new DateOnly(2027, 3, 21); // ۱۴۰۶/۰۱/۰۱ — سالگرد دقیق دوازده‌ماهگی
        var cancel = new DateOnly(2026, 4, 21); // یک ماه کامل

        var (_, elapsed, total, elapsedPremium) =
            CancellationRefundCalculator.Suggest(12_000_000m, 0m, Start, end, cancel);

        Assert.Equal(1, elapsed);
        Assert.Equal(12, total);
        Assert.Equal(1_000_000m, elapsedPremium);
    }

    [Fact]
    public void Cancellation_at_the_end_suggests_no_refund()
    {
        // پایان پوشش یک روز مانده به سالگرد دوازده‌ماهگی است؛ در پایان پوشش پرداخت نمی‌شود.
        var (suggested, elapsed, total, elapsedPremium) =
            CancellationRefundCalculator.Suggest(10_000_000m, 10_000_000m, Start, End, End);

        Assert.Equal(total, elapsed);
        Assert.Equal(10_000_000m, elapsedPremium);
        Assert.Equal(0m, suggested);
    }
}

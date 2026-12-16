using Aqsat.Application.Endorsements;

namespace Aqsat.UnitTests.Endorsements;

/// <summary>
/// مطالبه از مشتری هنگام ابطال: سهم حق بیمهٔ مدت سپری‌شده منهای پول واقعاً وصول‌شده، حداقل صفر.
/// هرچه وصول‌شده کمتر از سهم مدت سپری‌شده باشد، همان اختلاف بدهی باز مشتری است.
/// </summary>
public class CancellationDebtCalculatorTests
{
    private static readonly DateOnly Start = new(2026, 3, 21);   // ۱۴۰۵/۰۱/۰۱
    private static readonly DateOnly End = new(2027, 3, 20);    // یک سال شمسی بعد

    [Fact]
    public void Nothing_collected_after_two_months_owes_the_whole_elapsed_share()
    {
        var cancel = new DateOnly(2026, 5, 22); // دو ماه کامل شمسی

        var debt = CancellationDebtCalculator.Debt(12_000_000m, 0m, Start, End, cancel);

        Assert.Equal(2_000_000m, debt);
    }

    [Fact]
    public void Partial_collection_is_subtracted_from_the_elapsed_share()
    {
        var cancel = new DateOnly(2026, 5, 22); // سهم مدت سپری‌شده ۲٬۰۰۰٬۰۰۰

        var debt = CancellationDebtCalculator.Debt(12_000_000m, 750_000m, Start, End, cancel);

        Assert.Equal(1_250_000m, debt);
    }

    [Fact]
    public void Collection_covering_the_elapsed_share_leaves_no_debt()
    {
        var cancel = new DateOnly(2026, 5, 22);

        var debt = CancellationDebtCalculator.Debt(12_000_000m, 3_000_000m, Start, End, cancel);

        Assert.Equal(0m, debt);
    }

    [Fact]
    public void Negative_collected_never_increases_the_debt()
    {
        var cancel = new DateOnly(2026, 9, 23); // شش ماه کامل — سهم ۶٬۰۰۰٬۰۰۰

        var debt = CancellationDebtCalculator.Debt(12_000_000m, -500_000m, Start, End, cancel);

        Assert.Equal(6_000_000m, debt);
    }
}

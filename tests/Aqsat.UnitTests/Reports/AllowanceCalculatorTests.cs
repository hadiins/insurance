using System.Globalization;
using Aqsat.Application.Reports;

namespace Aqsat.UnitTests.Reports;

/// <summary>
/// The four rules the allowance ladder must never break: the default is exactly the old
/// write-off, a closed month never moves (dated ladder), a slice measures the balance at its own
/// date (a later payment never erases it), and a rung can never credit a provision back.
/// </summary>
public class AllowanceCalculatorTests
{
    private static DateOnly D(string iso) => DateOnly.Parse(iso, CultureInfo.InvariantCulture);

    private static List<AllowanceTierStep> Ladder(params (int Days, decimal Percent)[] rungs)
    {
        var from = D("2026-01-01");
        return rungs.Select(r => new AllowanceTierStep(r.Days, r.Percent, from)).ToList();
    }

    [Fact]
    public void No_ladder_configured_books_the_whole_balance_once_at_the_old_write_off_date()
    {
        var deadline = D("2026-06-15");
        const int threshold = 30;

        var slice = Assert.Single(AllowanceCalculator.RecognizedIn(
            deadline, 750_000m, [], threshold, [], D("2026-06-01"), D("2026-08-31")));

        // Byte-for-byte the old behavior: 100% at deadline + threshold, nothing else.
        Assert.Equal(WriteOffWindow.WriteOffDate(deadline, threshold), slice.Date);
        Assert.Equal(750_000m, slice.Amount);
        Assert.True(WriteOffWindow.IsWrittenOffIn(deadline, threshold, D("2026-06-01"), D("2026-08-31")));
    }

    [Fact]
    public void A_ladder_spreads_the_balance_over_the_periods_each_rung_is_reached()
    {
        var ladder = Ladder((30, 10m), (60, 30m), (90, 50m), (120, 100m));
        var deadline = D("2026-04-01");

        // Rungs: 10% on 1 May, 30% on 31 May, 50% on 30 June, 100% on 30 July — both May rungs
        // land in the same month, which therefore carries two separate slices (10% + 20%).
        var may = AllowanceCalculator.RecognizedIn(
            deadline, 1_000_000m, [], 30, ladder, D("2026-05-01"), D("2026-05-31"));
        Assert.Equal(2, may.Count);
        Assert.Equal(300_000m, may.Sum(s => s.Amount));
        var june = Assert.Single(AllowanceCalculator.RecognizedIn(
            deadline, 1_000_000m, [], 30, ladder, D("2026-06-01"), D("2026-06-30")));
        Assert.Equal(200_000m, june.Amount);
        var july = Assert.Single(AllowanceCalculator.RecognizedIn(
            deadline, 1_000_000m, [], 30, ladder, D("2026-07-01"), D("2026-07-31")));
        Assert.Equal(500_000m, july.Amount);

        // Every rung is recognized exactly once, so the years add up to the balance — never more.
        var whole = AllowanceCalculator.RecognizedIn(
            deadline, 1_000_000m, [], 30, ladder, D("2026-01-01"), D("2026-12-31"));
        Assert.Equal(4, whole.Count);
        Assert.Equal(1_000_000m, whole.Sum(s => s.Amount));
    }

    [Fact]
    public void The_ladder_version_governs_by_the_installments_deadline_so_a_later_change_never_rewrites_an_earlier_month()
    {
        // 100% was the policy when the May default happened; the agency tightened it to 10% in July.
        var versions = new List<AllowanceTierStep>
        {
            new(30, 100m, D("2026-01-01")),
            new(30, 10m, D("2026-07-01")),
        };

        var slice = Assert.Single(AllowanceCalculator.RecognizedIn(
            D("2026-05-01"), 900_000m, [], 30, versions, D("2026-05-01"), D("2026-12-31")));

        // The closed month keeps 100%: a later ladder change can never move it.
        Assert.Equal(900_000m, slice.Amount);
        Assert.Equal(D("2026-05-31"), slice.Date);
    }

    [Fact]
    public void A_ladder_recorded_today_never_reprovisions_defaults_that_predate_it()
    {
        // The ladder starts 1 July; a default from May was governed by the old rule (100% at the
        // threshold), and adding the ladder must neither apply 10% retroactively nor zero it out.
        var ladder = new List<AllowanceTierStep> { new(30, 10m, D("2026-07-01")) };

        var slice = Assert.Single(AllowanceCalculator.RecognizedIn(
            D("2026-05-01"), 900_000m, [], 30, ladder, D("2026-01-01"), D("2026-12-31")));

        Assert.Equal(D("2026-05-31"), slice.Date);
        Assert.Equal(900_000m, slice.Amount);
    }

    [Fact]
    public void A_slice_uses_the_balance_outstanding_on_its_own_date_so_a_later_payment_never_erases_it()
    {
        var ladder = Ladder((30, 50m), (90, 100m));
        var deadline = D("2026-04-01");
        var allocations = new List<(DateOnly PaidOn, decimal Amount)>
        {
            // Paid after the 30-day rung (1 May), so that rung sees the full balance.
            (D("2026-05-10"), 400_000m),
            // Paid after the 90-day rung (30 June), so it is not seen there either.
            (D("2026-07-20"), 600_000m),
        };

        var may = Assert.Single(AllowanceCalculator.RecognizedIn(
            deadline, 1_000_000m, allocations, 30, ladder, D("2026-05-01"), D("2026-05-31")));
        Assert.Equal(500_000m, may.Amount);

        var june = Assert.Single(AllowanceCalculator.RecognizedIn(
            deadline, 1_000_000m, allocations, 30, ladder, D("2026-06-01"), D("2026-06-30")));
        Assert.Equal(300_000m, june.Amount);

        // And the past slices never change when the report is run again: both are pinned by date.
        var again = AllowanceCalculator.RecognizedIn(
            deadline, 1_000_000m, allocations, 30, ladder, D("2026-05-01"), D("2026-05-31"));
        Assert.Equal(500_000m, again[0].Amount);
    }

    [Fact]
    public void A_ladder_that_goes_down_never_credits_a_provision_back()
    {
        // A hand-edited 50% → 20% ladder is a typo, not a refund: the clamp holds at 50%.
        var ladder = Ladder((30, 50m), (60, 20m));

        var whole = AllowanceCalculator.RecognizedIn(
            D("2026-04-01"), 1_000_000m, [], 30, ladder, D("2026-05-01"), D("2026-12-31"));

        Assert.Equal(500_000m, Assert.Single(whole).Amount);
    }

    [Fact]
    public void A_settled_or_write_off_free_installment_contributes_nothing()
    {
        Assert.Empty(AllowanceCalculator.RecognizedIn(D("2026-04-01"), 0m, [], 30, [], D("2026-05-01"), D("2026-05-31")));
    }
}

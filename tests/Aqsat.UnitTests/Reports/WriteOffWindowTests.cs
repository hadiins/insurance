using Aqsat.Application.Reports;

namespace Aqsat.UnitTests.Reports;

public class WriteOffWindowTests
{
    private static DateOnly D(string iso) => DateOnly.Parse(iso, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void Threshold_zero_writes_off_on_the_deadline_itself()
    {
        Assert.Equal(D("2026-06-10"), WriteOffWindow.WriteOffDate(D("2026-06-10"), 0));
    }

    [Fact]
    public void The_recovery_window_moves_the_recognition_date_not_the_deadline()
    {
        Assert.Equal(D("2026-07-30"), WriteOffWindow.WriteOffDate(D("2026-06-30"), 30));
    }

    // The defect this replaced: the same closed month returned a different net profit depending on
    // the day it was run, because it compared against IranClock.Today() instead of the period.
    [Fact]
    public void A_closed_month_reports_the_same_write_off_whenever_it_is_run()
    {
        var deadline = D("2026-06-05");
        var june = (From: D("2026-06-01"), To: D("2026-06-30"));

        var firstRun = WriteOffWindow.IsWrittenOffIn(deadline, 30, june.From, june.To);
        var secondRun = WriteOffWindow.IsWrittenOffIn(deadline, 30, june.From, june.To);

        Assert.Equal(firstRun, secondRun);
        // 5 June + 30 days = 5 July, so June must NOT carry this one — it belongs to July, and
        // that answer can no longer flip when the report is opened a week later.
        Assert.False(firstRun);
        Assert.True(WriteOffWindow.IsWrittenOffIn(deadline, 30, D("2026-07-01"), D("2026-07-31")));
    }

    // Second half of the same defect: a deadline within `threshold` days of the period end was
    // expensed in NO period at all — not in the one it fell in (too early) and not in any later
    // one (the window filtered on the deadline, which was already behind it).
    [Fact]
    public void A_deadline_near_the_period_end_is_expensed_exactly_once_in_a_later_period()
    {
        var deadline = D("2026-06-25");
        const int threshold = 30;

        var months = new[]
        {
            (D("2026-06-01"), D("2026-06-30")),
            (D("2026-07-01"), D("2026-07-31")),
            (D("2026-08-01"), D("2026-08-31")),
            (D("2026-09-01"), D("2026-09-30")),
        };

        var hits = months.Count(m => WriteOffWindow.IsWrittenOffIn(deadline, threshold, m.Item1, m.Item2));

        Assert.Equal(1, hits);
        // 25 June + 30 days = 25 July.
        Assert.True(WriteOffWindow.IsWrittenOffIn(deadline, threshold, D("2026-07-01"), D("2026-07-31")));
    }

    [Fact]
    public void The_deadline_range_shifts_the_period_back_by_the_threshold()
    {
        var (from, to) = WriteOffWindow.DeadlineRange(D("2026-06-01"), D("2026-06-30"), 30);

        Assert.Equal(D("2026-05-02"), from);
        Assert.Equal(D("2026-05-31"), to);
    }

    [Fact]
    public void A_negative_threshold_is_rejected_rather_than_silently_shifting_the_window_forward()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WriteOffWindow.DeadlineRange(D("2026-06-01"), D("2026-06-30"), -1));
    }
}

using Aqsat.Infrastructure.Jobs;

namespace Aqsat.UnitTests.Sms;

/// <summary>
/// Pure unit tests for <see cref="ReminderOffsetSelector"/> — the extracted offset selection that
/// CLAUDE.md rule 25's cost control and the whole early-warning product depend on. The regression
/// these lock down: the selection used to be inline with <c>DefaultIfEmpty().Min()</c> and treated
/// <c>0</c> as "nothing missed", so the default <c>"7,3,0"</c> schedule never sent a catch-up for a
/// missed due-date reminder (offset 0) — the single most urgent one.
/// </summary>
public class SmsReminderOffsetTests
{
    private static readonly int[] DefaultOffsets = [7, 3, 0];

    private static HashSet<int> Offsets(params int[] values) => [.. values];

    private static HashSet<int> Sent(params int[] values) => [.. values];

    [Fact]
    public void Exact_configured_day_sends_that_offset()
    {
        Assert.Equal<int?>(7, ReminderOffsetSelector.SelectReminderOffset(7, Offsets(DefaultOffsets), Sent()));
        Assert.Equal<int?>(3, ReminderOffsetSelector.SelectReminderOffset(3, Offsets(DefaultOffsets), Sent()));
        Assert.Equal<int?>(0, ReminderOffsetSelector.SelectReminderOffset(0, Offsets(DefaultOffsets), Sent()));
    }

    [Fact]
    public void Exact_configured_day_already_sent_sends_nothing()
    {
        Assert.Null(ReminderOffsetSelector.SelectReminderOffset(7, Offsets(DefaultOffsets), Sent(7)));
        Assert.Null(ReminderOffsetSelector.SelectReminderOffset(0, Offsets(DefaultOffsets), Sent(0)));
    }

    [Fact]
    public void Day_between_offsets_sends_the_smallest_already_passed_offset_never_sent()
    {
        // 2 days before due: 7 and 3 are already passed; 3 is the closest of them → catch up on 3.
        Assert.Equal<int?>(3, ReminderOffsetSelector.SelectReminderOffset(2, Offsets(DefaultOffsets), Sent()));
    }

    [Fact]
    public void Catch_up_skips_a_higher_offset_already_sent_and_picks_the_next_one()
    {
        // 1 day before due with the 3-day reminder already sent → the 7-day one was missed → send it.
        Assert.Equal<int?>(7, ReminderOffsetSelector.SelectReminderOffset(1, Offsets(DefaultOffsets), Sent(3)));
    }

    [Fact]
    public void Offset_zero_is_caught_up_after_the_due_date_passed_never_dropped()
    {
        // REGRESSION: the due-date reminder (offset 0) was never sent when its own day was missed,
        // because the old selector reported `0` and the caller read that as "nothing missed".
        Assert.Equal<int?>(0, ReminderOffsetSelector.SelectReminderOffset(-1, Offsets(DefaultOffsets), Sent(7, 3)));
    }

    [Fact]
    public void All_offsets_missed_still_picks_offset_zero()
    {
        // Nothing was ever sent and the installment is long overdue: the catch-up must still be the
        // due-date reminder (offset 0), not "nothing".
        Assert.Equal<int?>(0, ReminderOffsetSelector.SelectReminderOffset(-5, Offsets(DefaultOffsets), Sent()));
    }

    [Fact]
    public void Nothing_is_due_when_today_is_before_every_configured_offset()
    {
        Assert.Null(ReminderOffsetSelector.SelectReminderOffset(30, Offsets(DefaultOffsets), Sent()));
        Assert.Null(ReminderOffsetSelector.SelectReminderOffset(8, Offsets(DefaultOffsets), Sent()));
    }

    [Fact]
    public void Overdue_installment_with_every_offset_already_sent_sends_nothing()
    {
        Assert.Null(ReminderOffsetSelector.SelectReminderOffset(-3, Offsets(DefaultOffsets), Sent(7, 3, 0)));
    }

    [Fact]
    public void Empty_offset_list_sends_nothing()
    {
        Assert.Null(ReminderOffsetSelector.SelectReminderOffset(0, Offsets(), Sent()));
        Assert.Null(ReminderOffsetSelector.SelectReminderOffset(-10, Offsets(), Sent()));
    }

    [Fact]
    public void A_single_custom_offset_is_honoured_both_exactly_and_as_a_catch_up()
    {
        Assert.Equal<int?>(14, ReminderOffsetSelector.SelectReminderOffset(14, Offsets(14), Sent()));
        Assert.Equal<int?>(14, ReminderOffsetSelector.SelectReminderOffset(9, Offsets(14), Sent()));
        Assert.Null(ReminderOffsetSelector.SelectReminderOffset(9, Offsets(14), Sent(14)));
        Assert.Null(ReminderOffsetSelector.SelectReminderOffset(15, Offsets(14), Sent()));
    }
}

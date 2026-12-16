namespace Aqsat.Application.Reports;

/// <summary>
/// docs/PHASE-1-SPEC.md §3.6 — سوخت نکول (default write-off) is recognized when the recovery
/// window has actually elapsed, so its recognition date is
/// <c>WriteOffDate = SettlementDeadline + thresholdDays</c>, and a period's expense is every
/// installment whose WriteOffDate falls inside that period.
///
/// The earlier rule selected installments whose *deadline* fell in the period and then compared
/// against <c>IranClock.Today()</c>, which had two consequences:
///  1. the same closed month reported a DIFFERENT net profit depending on the day it was run
///     (an installment 20 days past its deadline today was not written off; 11 days later it was,
///     and the June report changed while June was long gone), and
///  2. an installment whose deadline fell within <c>thresholdDays</c> of the period end was never
///     written off at all — not in that period (too early), and not in any later one either,
///     because the window filtered on the deadline and that deadline was already behind it.
/// Recognizing on the write-off date fixes both: every defaulted installment is expensed exactly
/// once, in a period that is already closed and can never move again.
/// </summary>
public static class WriteOffWindow
{
    /// <summary>The deadline range whose WriteOffDate lands inside [from, to]. Shifting the period
    /// back by the threshold keeps the query on a plain indexed <c>SettlementDeadline</c> range, so
    /// no date arithmetic has to run inside SQL Server.</summary>
    public static (DateOnly From, DateOnly To) DeadlineRange(DateOnly from, DateOnly to, int thresholdDays)
    {
        if (thresholdDays < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(thresholdDays), "مهلت سوخت نکول نمی‌تواند منفی باشد.");
        }

        return (from.AddDays(-thresholdDays), to.AddDays(-thresholdDays));
    }

    /// <summary>The date the default is actually expensed — the deadline plus the recovery
    /// window. Used as the line item's event date so the Jalali-month breakdown files it in the
    /// month it was recognized, not in the month the installment happened to fall due.</summary>
    public static DateOnly WriteOffDate(DateOnly settlementDeadline, int thresholdDays) =>
        settlementDeadline.AddDays(thresholdDays);

    /// <summary>True when this installment is written off inside [from, to] — the in-memory
    /// counterpart of <see cref="DeadlineRange"/>, so a unit test can pin the period boundary
    /// without a database.</summary>
    public static bool IsWrittenOffIn(DateOnly settlementDeadline, int thresholdDays, DateOnly from, DateOnly to)
    {
        var writeOffDate = WriteOffDate(settlementDeadline, thresholdDays);
        return writeOffDate >= from && writeOffDate <= to;
    }
}

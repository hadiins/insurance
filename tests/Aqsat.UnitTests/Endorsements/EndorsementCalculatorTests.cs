using Aqsat.Application.Endorsements;

namespace Aqsat.UnitTests.Endorsements;

/// <summary>
/// docs/PHASE-1-SPEC.md §2.6 — the endorsement redistribution is a money rule: the open
/// installments must total the new amount to the rial, no installment may fall below what the
/// customer already paid, and settled installments never move (the caller excludes them).
/// </summary>
public class EndorsementCalculatorTests
{
    [Fact]
    public void Splits_evenly_and_puts_the_rounding_remainder_on_the_last_installment()
    {
        var (amounts, error) = EndorsementCalculator.Redistribute(
            1_000_000m, new decimal[] { 0m, 0m, 0m });

        Assert.Null(error);
        Assert.Equal(new decimal[] { 333_333m, 333_333m, 333_334m }, amounts);
        Assert.Equal(1_000_000m, amounts!.Sum());
    }

    [Fact]
    public void Never_reduces_an_installment_below_its_paid_amount_and_pushes_excess_later()
    {
        // Third installment already paid 500,000; the equal share (333,333) is below that floor, so
        // the shortfall must come off a later installment that still has headroom.
        var (amounts, error) = EndorsementCalculator.Redistribute(
            1_000_000m, new decimal[] { 0m, 0m, 500_000m });

        Assert.Null(error);
        Assert.Equal(500_000m, amounts![2]);
        Assert.True(amounts[0] >= 0m && amounts[1] >= 0m);
        Assert.Equal(1_000_000m, amounts.Sum());
    }

    [Fact]
    public void A_floor_above_the_equal_share_takes_room_from_previous_installments_too()
    {
        // The first installment already paid 600,000: the remaining 400,000 must land on the second.
        var (amounts, error) = EndorsementCalculator.Redistribute(
            1_000_000m, new decimal[] { 600_000m, 0m });

        Assert.Null(error);
        Assert.Equal(new decimal[] { 600_000m, 400_000m }, amounts);
    }

    [Fact]
    public void Refuses_a_target_below_the_total_already_paid()
    {
        var (amounts, error) = EndorsementCalculator.Redistribute(
            500_000m, new decimal[] { 300_000m, 300_000m });

        Assert.Null(amounts);
        Assert.Equal(EndorsementCalculator.TargetBelowPaymentsError, error);
    }

    [Fact]
    public void Refuses_a_target_that_is_too_small_to_give_every_installment_a_positive_amount()
    {
        var (amounts, error) = EndorsementCalculator.Redistribute(
            1.5m, new decimal[] { 0m, 0m });

        Assert.Null(amounts);
        Assert.Equal(EndorsementCalculator.TargetTooSmallError, error);
    }

    [Fact]
    public void Refuses_when_every_installment_is_settled()
    {
        var (amounts, error) = EndorsementCalculator.Redistribute(0m, Array.Empty<decimal>());

        Assert.Null(amounts);
        Assert.Equal(EndorsementCalculator.NoOpenInstallmentsError, error);
    }

    [Fact]
    public void A_single_open_installment_takes_the_whole_target()
    {
        var (amounts, error) = EndorsementCalculator.Redistribute(7_700_001m, new decimal[] { 100_000m });

        Assert.Null(error);
        Assert.Equal(new decimal[] { 7_700_001m }, amounts);
    }
}

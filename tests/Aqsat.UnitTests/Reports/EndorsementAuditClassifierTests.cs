using Aqsat.Application.Reports;

namespace Aqsat.UnitTests.Reports;

/// <summary>
/// «گزارش الحاقیه‌های نقدی» — the flags are what the owner acts on, so they are pinned here:
/// a paid-then-raised cash policy must read as a debtor, never as «تسویه شده», and an overpayment
/// must surface as a credit instead of hiding under a zero balance.
/// </summary>
public class EndorsementAuditClassifierTests
{
    [Fact]
    public void A_raised_total_after_full_payment_reads_as_a_debtor()
    {
        var flags = EndorsementAuditClassifier.Flags(
            outstanding: 1_200_000m, expectedCommission: 0m, recordedCommission: 0m, missingCollectibleCount: 0);

        Assert.Contains(EndorsementAuditClassifier.Debtor, flags);
        Assert.DoesNotContain(EndorsementAuditClassifier.CustomerCredit, flags);
    }

    [Fact]
    public void An_overpayment_is_reported_as_customer_credit_not_as_settled()
    {
        var flags = EndorsementAuditClassifier.Flags(
            outstanding: -350_000m, expectedCommission: 0m, recordedCommission: 0m, missingCollectibleCount: 0);

        Assert.Contains(EndorsementAuditClassifier.CustomerCredit, flags);
        Assert.DoesNotContain(EndorsementAuditClassifier.Debtor, flags);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void A_zero_balance_carries_neither_side_flag(int missingCollectible)
    {
        var flags = EndorsementAuditClassifier.Flags(
            outstanding: 0m, expectedCommission: 0m, recordedCommission: 0m, missingCollectibleCount: missingCollectible);

        Assert.DoesNotContain(EndorsementAuditClassifier.Debtor, flags);
        Assert.DoesNotContain(EndorsementAuditClassifier.CustomerCredit, flags);
    }

    [Fact]
    public void A_commission_ledger_behind_the_current_premium_is_flagged_with_the_exact_gap()
    {
        // 24,000,000 net premium at 10% deserves 2,400,000; the ledger still holds the pre-endorsement
        // 2,000,000. The gap is the unpaid increase and must never be rounded to zero.
        var flags = EndorsementAuditClassifier.Flags(
            outstanding: 0m, expectedCommission: 2_400_000m, recordedCommission: 2_000_000m, missingCollectibleCount: 0);

        Assert.Contains(EndorsementAuditClassifier.CommissionGap, flags);
    }

    [Fact]
    public void A_ledger_that_already_matches_the_premium_is_not_flagged()
    {
        var flags = EndorsementAuditClassifier.Flags(
            outstanding: 0m, expectedCommission: 2_000_000m, recordedCommission: 2_000_000m, missingCollectibleCount: 0);

        Assert.Empty(flags);
    }

    [Fact]
    public void An_endorsement_without_a_recorded_collectible_is_called_out()
    {
        var flags = EndorsementAuditClassifier.Flags(
            outstanding: 0m, expectedCommission: 0m, recordedCommission: 0m, missingCollectibleCount: 1);

        Assert.Equal(new[] { EndorsementAuditClassifier.CollectibleMissing }, flags);
    }
}

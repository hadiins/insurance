using Aqsat.Application.Commission;
using Aqsat.Domain;

namespace Aqsat.UnitTests.Commission;

/// <summary>
/// docs/PHASE-1-SPEC.md §3.5 / CLAUDE.md money rules — the marketer commission base is the net
/// premium. Once the statutory levies («عوارض») are their own column (Policy.Levies), the base is
/// genuinely net: the levy is still owed by the customer (TotalReceivable) but never earns
/// commission, because that money is not the agency's and never reaches the insurer's commission.
/// </summary>
public class LeviesAndCommissionBaseTests
{
    [Fact]
    public void The_statutory_levy_is_owed_by_the_customer_even_though_it_is_not_the_commission_base()
    {
        var policy = new Policy { NetPremium = 8_100_000m, Levies = 900_000m, ServiceFee = 500_000m };

        // 8.1M premium + 0.9M levy + 0.5M fee — dropping the levy from the bill would leave the
        // customer owing less than the premium the insurer actually issued.
        Assert.Equal(9_500_000m, policy.TotalReceivable);
        // FinancedAmount is what the installments divide: the whole bill minus the down payment.
        Assert.Equal(9_500_000m, policy.FinancedAmount);
    }

    [Fact]
    public void Commission_is_earned_on_the_net_premium_only_never_on_the_levy()
    {
        var policy = new Policy { NetPremium = 8_100_000m, Levies = 900_000m, ServiceFee = 500_000m };
        var installmentId = Guid.NewGuid();

        var slices = CommissionGenerator.Generate(
            policy.NetPremium, 10m, policy.TotalReceivable, 0m, [(installmentId, policy.TotalReceivable)]);

        // 10% of 8.1M. Commissioning 10% of the 9.5M receivable instead would hand the marketer
        // 950,000 — 140,000 of it earned on money that was never the agency's.
        Assert.Equal(810_000m, slices.Sum(s => s.Amount));
        Assert.Equal(140_000m, 950_000m - slices.Sum(s => s.Amount));
    }
}

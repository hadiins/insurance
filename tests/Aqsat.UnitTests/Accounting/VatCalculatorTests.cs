using Aqsat.Application.Common;

namespace Aqsat.UnitTests.Accounting;

public class VatCalculatorTests
{
    [Fact]
    public void No_configured_rate_means_no_vat_so_nothing_changes_for_existing_policies()
    {
        Assert.Equal(0m, VatCalculator.Amount(500_000m, null));
    }

    [Fact]
    public void Vat_is_a_percentage_of_the_service_fee_and_not_of_the_premium()
    {
        Assert.Equal(50_000m, VatCalculator.Amount(500_000m, 10m));
        Assert.Equal(45_000m, VatCalculator.Amount(500_000m, 9m));
    }

    [Fact]
    public void The_amount_is_whole_toman_because_every_money_column_is_decimal_18_0()
    {
        // 1,234,567 × 10% = 123,456.7 — the half-toman remainder is rounded away from zero,
        // never truncated and never left as a fraction SQL Server would round silently.
        Assert.Equal(123_457m, VatCalculator.Amount(1_234_567m, 10m));
        Assert.Equal(123_457m, VatCalculator.Amount(1_234_565m, 10m));
    }

    [Fact]
    public void A_negative_rate_is_rejected_rather_than_silently_crediting_the_customer()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => VatCalculator.Amount(500_000m, -1m));
    }
}

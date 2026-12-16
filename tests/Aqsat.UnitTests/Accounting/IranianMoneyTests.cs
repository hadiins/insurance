using Aqsat.Application.Common;

namespace Aqsat.UnitTests.Accounting;

public class IranianMoneyTests
{
    [Fact]
    public void A_whole_toman_amount_converts_exactly()
    {
        Assert.Equal(9_000_000m, IranianMoney.RialsToToman(90_000_000m));
        Assert.Equal(0m, IranianMoney.RialsToToman(0m));
    }

    [Fact]
    public void A_sub_ten_rial_remainder_rounds_half_away_from_zero_in_one_stated_place()
    {
        // 15 rials -> 1.5 toman -> 2; 14 -> 1.4 -> 1; 5 -> 0.5 -> 1. Explicit here, not an
        // implicit cast at the DB boundary where nothing records what happened to the remainder.
        Assert.Equal(2m, IranianMoney.RialsToToman(15m));
        Assert.Equal(1m, IranianMoney.RialsToToman(14m));
        Assert.Equal(1m, IranianMoney.RialsToToman(5m));
    }
}

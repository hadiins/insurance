using Aqsat.Application.Commission;

namespace Aqsat.UnitTests.Commission;

public class CommissionReleaseTests
{
    [Theory]
    [InlineData(0, 12_500_000, 10_000_000, 0)]
    [InlineData(1_000_000, 12_500_000, 10_000_000, 800_000)]
    [InlineData(1_000_000, 12_500_000, 12_000_000, 960_000)]
    [InlineData(1_000_000, 12_500_000, 12_500_000, 1_000_000)]
    public void Release_follows_the_collected_share(
        decimal amount, decimal totalCollectible, decimal collected, decimal expected)
    {
        Assert.Equal(expected, CommissionRelease.Released(amount, totalCollectible, collected));
    }

    [Fact]
    public void Release_never_exceeds_the_slice_or_goes_negative()
    {
        Assert.Equal(500_000m, CommissionRelease.Released(500_000m, 1_000m, 2_000m));
        Assert.Equal(0m, CommissionRelease.Released(500_000m, 1_000m, -10m));
        Assert.Equal(0m, CommissionRelease.Released(0m, 1_000m, 1_000m));
        Assert.Equal(0m, CommissionRelease.Released(500_000m, 0m, 0m));
    }

    [Fact]
    public void Release_rounds_half_up_to_whole_toman()
    {
        // 100 × 5 / 8 = 62.5 — every other money path rounds away from zero.
        Assert.Equal(63m, CommissionRelease.Released(100m, 8m, 5m));
    }

    [Fact]
    public void Expected_commission_uses_the_new_premium_and_never_goes_negative()
    {
        Assert.Equal(1_000_000m, CommissionRelease.Expected(12_500_000m, 8m));
        Assert.Equal(0m, CommissionRelease.Expected(-5_000_000m, 8m));
    }
}

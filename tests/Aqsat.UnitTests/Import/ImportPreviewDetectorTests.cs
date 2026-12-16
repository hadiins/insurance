using Aqsat.Application.Import;

namespace Aqsat.UnitTests.Import;

/// <summary>
/// The preview's currency guess is advisory (docs/PHASE-1-SPEC.md §4.3) — but a guess that is wrong
/// is worse than no guess: the old single 5,000,000 cutoff offered "rials" for every premium above
/// five million toman, so a 6,000,000-toman policy was presented for import as 600,000. The two
/// ranges overlap between 1M and 10M, so that band now says Unknown and the operator chooses.
/// </summary>
public class ImportPreviewDetectorTests
{
    private static string[] Samples(params decimal[] values) =>
        values.Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();

    [Fact]
    public void A_typical_toman_premium_is_suggested_as_toman()
    {
        Assert.Equal(DetectedCurrencyScale.LikelyToman, ImportPreviewDetector.DetectCurrencyScale(Samples(800_000m, 950_000m)));
    }

    [Fact]
    public void A_typical_rial_premium_is_suggested_as_rials()
    {
        Assert.Equal(DetectedCurrencyScale.LikelyRials, ImportPreviewDetector.DetectCurrencyScale(Samples(60_000_000m, 95_000_000m)));
    }

    [Fact]
    public void A_premium_in_the_overlapping_range_is_never_guessed_as_rials()
    {
        // 6,000,000 toman premium: the old cutoff divided it by ten and imported 600,000.
        Assert.Equal(DetectedCurrencyScale.Unknown, ImportPreviewDetector.DetectCurrencyScale(Samples(6_000_000m)));
        Assert.Equal(DetectedCurrencyScale.Unknown, ImportPreviewDetector.DetectCurrencyScale(Samples(8_500_000m, 5_000_000m)));
    }

    [Fact]
    public void An_empty_or_non_numeric_column_is_unknown()
    {
        Assert.Equal(DetectedCurrencyScale.Unknown, ImportPreviewDetector.DetectCurrencyScale([]));
        Assert.Equal(DetectedCurrencyScale.Unknown, ImportPreviewDetector.DetectCurrencyScale(["الف", "ب"]));
    }
}

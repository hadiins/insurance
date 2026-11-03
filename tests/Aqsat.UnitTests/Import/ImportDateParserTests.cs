using System.Globalization;
using Aqsat.Application.Import;

namespace Aqsat.UnitTests.Import;

/// <summary>
/// docs/PHASE-1-SPEC.md §4.3 — the date half of the import parsing rules. Pure function, no
/// database. Expected Gregorian values are derived with PersianCalendar itself (never hand-converted
/// literals), so a test can't re-encode the same conversion mistake the code is meant to avoid.
///
/// Registered because a Fanavaran/cartable workbook carries these date cells as *text*, and Persian
/// or Arabic-Indic digits are common in copy-pasted Iranian files (see DigitNormalizer's own
/// contract) — the parser must normalize before int.TryParse.
/// </summary>
public class ImportDateParserTests
{
    private static readonly PersianCalendar Persian = new();

    private static DateOnly FromPersian(int year, int month, int day) =>
        DateOnly.FromDateTime(Persian.ToDateTime(year, month, day, 0, 0, 0, 0));

    [Fact]
    public void Jalali_cell_parses_to_the_gregorian_date_the_persian_calendar_maps_it_to()
    {
        Assert.True(ImportDateParser.TryParse("1403/05/12", DetectedDateFormat.Jalali, out var result));
        Assert.Equal(FromPersian(1403, 5, 12), result);
    }

    [Fact]
    public void Jalali_cell_with_dashes_parses()
    {
        Assert.True(ImportDateParser.TryParse("1403-05-12", DetectedDateFormat.Jalali, out var result));
        Assert.Equal(FromPersian(1403, 5, 12), result);
    }

    [Fact]
    public void Gregorian_cell_parses_as_a_plain_civil_date()
    {
        Assert.True(ImportDateParser.TryParse("2026-03-17", DetectedDateFormat.Gregorian, out var result));
        Assert.Equal(new DateOnly(2026, 3, 17), result);
    }

    [Fact]
    public void Persian_digits_are_normalized_before_parsing()
    {
        Assert.True(ImportDateParser.TryParse("۱۴۰۳/۰۵/۱۲", DetectedDateFormat.Jalali, out var result));
        Assert.Equal(FromPersian(1403, 5, 12), result);
    }

    [Fact]
    public void Arabic_indic_digits_are_normalized_before_parsing()
    {
        Assert.True(ImportDateParser.TryParse("١٤٠٣/٠٥/١٢", DetectedDateFormat.Jalali, out var result));
        Assert.Equal(FromPersian(1403, 5, 12), result);
    }

    [Theory]
    [InlineData("\u200c۱۴۰۳/۰۵/۱۲")]              // leading ZWNJ
    [InlineData("۱۴۰۳\u200c/۰۵/۱۲")]              // ZWNJ between year and separator
    [InlineData("۱۴۰۳/۰۵/۱۲\u200f")]              // trailing RLM
    [InlineData("\u200d۱۴۰۳/۰۵/۱۲\u200e")]        // ZWJ + LRM
    public void invisible_characters_do_not_break_parsing(string raw)
    {
        Assert.True(ImportDateParser.TryParse(raw, DetectedDateFormat.Jalali, out var result));
        Assert.Equal(FromPersian(1403, 5, 12), result);
    }

    [Fact]
    public void Persian_digit_gregorian_cell_parses_when_the_operator_confirmed_gregorian()
    {
        Assert.True(ImportDateParser.TryParse("۲۰۲۶/۰۳/۱۷", DetectedDateFormat.Gregorian, out var result));
        Assert.Equal(new DateOnly(2026, 3, 17), result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\u200c")] // ZWNJ alone is not whitespace, so the blank check must survive it
    public void empty_or_invisible_only_cell_is_rejected(string raw)
    {
        Assert.False(ImportDateParser.TryParse(raw, DetectedDateFormat.Jalali, out var result));
        Assert.Equal(default(DateOnly), result);
    }

    [Fact]
    public void Null_cell_is_rejected()
    {
        Assert.False(ImportDateParser.TryParse(null, DetectedDateFormat.Jalali, out _));
    }

    [Theory]
    [InlineData("1403/13/01")]  // Jalali month 13 never exists
    [InlineData("1403/00/10")]  // month 0
    [InlineData("1403/05/32")]  // day 32
    [InlineData("1403/05")]     // only two parts
    [InlineData("1403/05/12/01")] // four parts
    [InlineData("not a date")]
    public void malformed_or_out_of_range_cell_is_rejected(string raw)
    {
        Assert.False(ImportDateParser.TryParse(raw, DetectedDateFormat.Jalali, out _));
    }

    [Fact]
    public void gregorian_parser_rejects_an_impossible_civil_date()
    {
        Assert.False(ImportDateParser.TryParse("2026/02/30", DetectedDateFormat.Gregorian, out _));
    }

    [Theory]
    [InlineData("1403.05.12")]  // dot is not a supported separator (only / and -)
    [InlineData("1403 05 12")]  // space is not a supported separator
    [InlineData("1403،05،12")]  // Arabic comma
    public void unsupported_separator_is_rejected(string raw)
    {
        Assert.False(ImportDateParser.TryParse(raw, DetectedDateFormat.Jalali, out _));
    }
}

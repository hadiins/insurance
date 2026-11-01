using Aqsat.Application.Numbering;

namespace Aqsat.UnitTests.Numbering;

/// <summary>docs/TASK-25-IDENTITY-VEHICLE.md §5.4/§8 — every Fanavaran plate text variant.</summary>
public class PlateParserTests
{
    [Fact]
    public void Spelled_out_format_parses()
    {
        var parts = PlateParser.Parse("55 الف 555 ایران 55");

        Assert.True(parts.IsParsed);
        Assert.Equal("55الف555-55", parts.Normalized);
    }

    [Fact]
    public void Compact_dashed_format_parses()
    {
        var parts = PlateParser.Parse("55الف555-55");

        Assert.True(parts.IsParsed);
        Assert.Equal("55الف555-55", parts.Normalized);
    }

    [Fact]
    public void Reversed_order_with_iran_prefix_parses()
    {
        var parts = PlateParser.Parse("ایران 55 - 555 الف 55");

        Assert.True(parts.IsParsed);
        Assert.Equal("55الف555-55", parts.Normalized);
    }

    [Fact]
    public void Latin_transliteration_parses()
    {
        var parts = PlateParser.Parse("55ALEF555IR55");

        Assert.True(parts.IsParsed);
        Assert.Equal("55الف555-55", parts.Normalized);
    }

    [Fact]
    public void Unrecognizable_text_fails_without_throwing_and_keeps_the_raw_value()
    {
        var parts = PlateParser.Parse("چیز نامفهوم");

        Assert.False(parts.IsParsed);
        Assert.Equal("چیز نامفهوم", parts.Raw);
        Assert.NotNull(parts.Note);
    }

    [Fact]
    public void Persian_digits_are_normalized_before_parsing()
    {
        var parts = PlateParser.Parse("۵۵ الف ۵۵۵ ایران ۵۵");

        Assert.True(parts.IsParsed);
        Assert.Equal("55الف555-55", parts.Normalized);
    }

    // Motorcycle plate tests — docs/TASK-25-IDENTITY-VEHICLE.md §5.2

    [Fact]
    public void ParseWithMotorcycle_parses_three_plus_five_digit_plate()
    {
        var parts = PlateParser.ParseWithMotorcycle("12345678");

        Assert.True(parts.IsParsed);
        Assert.Equal("123", parts.TwoDigit);
        Assert.Null(parts.Letter);
        Assert.Equal("45678", parts.ThreeDigit);
        Assert.Null(parts.IranCode);
        Assert.Equal("123-45678", parts.Normalized);
    }

    [Fact]
    public void ParseWithMotorcycle_parses_dashed_motorcycle_plate()
    {
        var parts = PlateParser.ParseWithMotorcycle("123-45678");

        Assert.True(parts.IsParsed);
        Assert.Equal("123", parts.TwoDigit);
        Assert.Equal("45678", parts.ThreeDigit);
        Assert.Equal("123-45678", parts.Normalized);
    }

    [Fact]
    public void ParseWithMotorcycle_parses_persian_digits()
    {
        var parts = PlateParser.ParseWithMotorcycle("۱۲۳۴۵۶۷۸");

        Assert.True(parts.IsParsed);
        Assert.Equal("123", parts.TwoDigit);
        Assert.Equal("45678", parts.ThreeDigit);
        Assert.Equal("123-45678", parts.Normalized);
    }

    [Fact]
    public void ParseWithMotorcycle_falls_back_to_car_format_for_non_motorcycle_plate()
    {
        var parts = PlateParser.ParseWithMotorcycle("55الف555-55");

        Assert.True(parts.IsParsed);
        Assert.Equal("55", parts.TwoDigit);
        Assert.Equal("الف", parts.Letter);
        Assert.Equal("555", parts.ThreeDigit);
        Assert.Equal("55", parts.IranCode);
        Assert.Equal("55الف555-55", parts.Normalized);
    }

    [Fact]
    public void ComposeMotorcycle_produces_dashed_format()
    {
        var composed = PlateParser.ComposeMotorcycle("123", "45678");

        Assert.Equal("123-45678", composed);
    }

    [Fact]
    public void ComposeMotorcycle_normalizes_persian_digits()
    {
        var composed = PlateParser.ComposeMotorcycle("۱۲۳", "۴۵۶۷۸");

        Assert.Equal("123-45678", composed);
    }
}

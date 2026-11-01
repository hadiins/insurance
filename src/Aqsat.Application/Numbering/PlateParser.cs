using System.Text.RegularExpressions;
using Aqsat.Application.Common;

namespace Aqsat.Application.Numbering;

public sealed record PlateParts(
    string Raw, string? TwoDigit, string? Letter, string? ThreeDigit, string? IranCode,
    string? Normalized, bool IsParsed, string? Note);

/// <summary>docs/TASK-25-IDENTITY-VEHICLE.md §5.4 — Fanavaran's plate text doesn't match our
/// format, and isn't even internally consistent (the "ایران"/"IR" marker is sometimes present,
/// sometimes the whole block is reversed). Failure never rejects the row (§5.4, verbatim) — the
/// raw plate stays on Vehicle.Plate regardless.</summary>
public static class PlateParser
{
    private static readonly string[] PersianLetters =
        ["الف", "ب", "پ", "ت", "ث", "ج", "د", "ز", "ژ", "س", "ش", "ص", "ط", "ع", "ف", "ق", "ک", "گ", "ل", "م", "ن", "و", "ه", "ی"];

    private static readonly Dictionary<string, string> LatinLetterMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ALEF"] = "الف", ["B"] = "ب", ["P"] = "پ", ["T"] = "ت", ["TH"] = "ث", ["J"] = "ج", ["D"] = "د",
        ["ZH"] = "ژ", ["Z"] = "ز", ["SH"] = "ش", ["S"] = "س", ["SA"] = "ص", ["TA"] = "ط", ["EIN"] = "ع",
        ["E"] = "ع", ["F"] = "ف", ["GH"] = "ق", ["Q"] = "ق", ["K"] = "ک", ["G"] = "گ", ["L"] = "ل",
        ["M"] = "م", ["N"] = "ن", ["V"] = "و", ["W"] = "و", ["H"] = "ه", ["Y"] = "ی",
    };

    private static readonly string LetterAlternation =
        string.Join("|", PersianLetters.Concat(LatinLetterMap.Keys).OrderByDescending(s => s.Length).Select(Regex.Escape));

    private static readonly Regex Forward = new(
        $@"(?<two>\d{{2}})\D*?(?<letter>{LetterAlternation})\D*?(?<three>\d{{3}})\D*?(?:ایران|IR)?\D*?(?<iran>\d{{2}})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Reversed order ("ایران ۵۵ - ۵۵۵ الف ۵۵") doesn't just move the marker to the front — the
    // whole block reads back-to-front, so three-digit and two-digit swap places too. Only
    // distinguishable from the forward format by the marker appearing first; without it, requiring
    // the marker keeps this from misreading an ordinary forward plate.
    private static readonly Regex Backward = new(
        $@"(?:ایران|IR)\D*?(?<iran>\d{{2}})\D*?(?<three>\d{{3}})\D*?(?<letter>{LetterAlternation})\D*?(?<two>\d{{2}})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Invisible = new("[‌‎‏]", RegexOptions.Compiled);

    // Motorcycle plates are letter-less: 3 + 5 digits ("123-45678", dash or space separated).
    // Tried before the car shapes — a pure-digit string must never fall into Forward's letter
    // alternation by accident.
    private static readonly Regex Motorcycle = new(
        @"(?<![\d])(?<two>\d{3})[\s\-−–]*?(?<three>\d{5})(?![\d])",
        RegexOptions.Compiled);

    public static PlateParts Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Fail(raw ?? string.Empty, "پلاک خالی است.");
        }

        var normalized = Invisible.Replace(DigitNormalizer.ToLatin(raw).Trim(), string.Empty);

        var match = Forward.Match(normalized);
        if (!match.Success)
        {
            match = Backward.Match(normalized);
        }

        if (!match.Success)
        {
            return Fail(raw, "قالب پلاک شناخته نشد.");
        }

        var letterToken = match.Groups["letter"].Value;
        var letter = PersianLetters.Contains(letterToken)
            ? letterToken
            : LatinLetterMap.GetValueOrDefault(letterToken, letterToken);

        var two = match.Groups["two"].Value;
        var three = match.Groups["three"].Value;
        var iran = match.Groups["iran"].Value;
        var composed = $"{two}{letter}{three}-{iran}";

        return new PlateParts(raw, two, letter, three, iran, composed, true, null);
    }

    private static PlateParts Fail(string raw, string note) => new(raw, null, null, null, null, null, false, note);

    /// <summary>docs/TASK-25-IDENTITY-VEHICLE.md §5.3 — the same composition the plate component
    /// itself builds from its four structured inputs, kept here so the backend never re-derives it
    /// differently. Digits are normalized to Latin since the component may forward Persian digits.</summary>
    public static string Compose(string twoDigit, string letter, string threeDigit, string iranCode) =>
        $"{DigitNormalizer.ToLatin(twoDigit)}{letter}{DigitNormalizer.ToLatin(threeDigit)}-{DigitNormalizer.ToLatin(iranCode)}";

    /// <summary>Motorcycle plates are letter-less: 3 + 5 digits composed as "123-45678". The two
    /// structured fields are reused (TwoDigit = first 3, ThreeDigit = last 5) so no schema change
    /// is needed — PlateThreeDigit's nvarchar(3) cap must be widened to 5 for this to land.</summary>
    public static string ComposeMotorcycle(string firstThree, string lastFive) =>
        $"{DigitNormalizer.ToLatin(firstThree)}-{DigitNormalizer.ToLatin(lastFive)}";

    /// <summary>Tries the motorcycle shape first (no letters at all), then the car shapes — the
    /// network-risk plate lookup and the import/backfill paths share this order.</summary>
    public static PlateParts ParseWithMotorcycle(string? raw)
    {
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var normalized = Invisible.Replace(DigitNormalizer.ToLatin(raw).Trim(), string.Empty);
            var moto = Motorcycle.Match(normalized);
            if (moto.Success)
            {
                var two = moto.Groups["two"].Value;
                var three = moto.Groups["three"].Value;
                return new PlateParts(raw, two, null, three, null, ComposeMotorcycle(two, three), true, null);
            }
        }

        return Parse(raw);
    }
}

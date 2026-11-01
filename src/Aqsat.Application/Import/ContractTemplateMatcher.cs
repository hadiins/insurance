using System.Text.RegularExpressions;
using Aqsat.Application.Common;
using Aqsat.Domain;

namespace Aqsat.Application.Import;

/// <summary>
/// The 80% problem (docs/PHASE-1-SPEC.md): most installment policies are identified by the
/// counterparty contract name, not the literal «اقساطی» label. Matching is contains-on-the-raw-
/// contract-column against each agency-configured ContractTemplate.ContractNamePattern — never a
/// hardcoded search for «اقساطی» itself, which would silently drop ~80% of real installment
/// policies (CLAUDE.md, docs/TASKS.md Task 7's check).
///
/// Both sides go through <see cref="NormalizePersianText"/> first: a source export and the pattern an
/// agency typed by hand routinely differ only orthographically (Arabic ك/ي vs Persian ک/ی, a ZWNJ, a
/// tatweel, doubled spaces). Without this the contains check silently fails a whole 60.6% bucket and
/// the row imports as non-installment.
/// </summary>
public static class ContractTemplateMatcher
{
    private static readonly Regex InvisibleAndTatweel = new("[\u200c\u200d\u200e\u200f\u0640]", RegexOptions.Compiled);
    private static readonly Regex MultipleSpaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>Digits to Latin, Arabic-Yeh/Kaf/Heh-with-Yeh to their Persian forms, drop
    /// ZWNJ/ZWJ/directional marks/tatweel, collapse runs of whitespace, trim. Not a general
    /// transliteration — only the variants that make the same Persian word compare unequal.</summary>
    public static string NormalizePersianText(string value)
    {
        var latin = DigitNormalizer.ToLatin(value);
        var persianLetters = latin
            .Replace('ي', 'ی')   // U+064A Arabic yeh -> U+06CC Persian yeh
            .Replace('ك', 'ک')   // U+0643 Arabic kaf -> U+06A9 Persian keheh
            .Replace('ۀ', 'ه');  // U+06C0 heh with yeh above -> heh
        var cleaned = InvisibleAndTatweel.Replace(persianLetters, string.Empty);
        return MultipleSpaces.Replace(cleaned, " ").Trim();
    }

    /// <summary>First template whose normalized pattern is contained in the normalized contract name,
    /// in the caller's own order (never re-sorted). Null when nothing matches — a blank contract name
    /// is a legitimate non-installment row (§4.1: ~9.4% of the real sample), not an error.</summary>
    public static ContractTemplate? Match(string contractName, IEnumerable<ContractTemplate> templates)
    {
        if (string.IsNullOrWhiteSpace(contractName))
        {
            return null;
        }

        var normalizedName = NormalizePersianText(contractName);
        if (normalizedName.Length == 0)
        {
            return null;
        }

        foreach (var template in templates)
        {
            if (string.IsNullOrWhiteSpace(template.ContractNamePattern))
            {
                continue;
            }

            var normalizedPattern = NormalizePersianText(template.ContractNamePattern);
            if (normalizedPattern.Length == 0)
            {
                continue;
            }

            if (normalizedName.Contains(normalizedPattern, StringComparison.Ordinal))
            {
                return template;
            }
        }

        return null;
    }
}

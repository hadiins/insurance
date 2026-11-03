using Aqsat.Application.Import;
using Aqsat.Domain;

namespace Aqsat.UnitTests.Import;

/// <summary>
/// The 80% problem's matching rule (docs/PHASE-1-SPEC.md §4.1/§4.3): a real export and the pattern
/// an agency typed differ only orthographically, and a missed match silently imports a whole
/// 60.6% bucket as non-installment. Pure function — no database, no workbook.
///
/// The Arabic-variant strings are written as escapes on purpose: the difference that matters is the
/// codepoint (U+064A yeh / U+0643 kaf vs U+06CC yeh / U+06A9 keheh), and a rendered literal makes
/// that impossible to see.
/// </summary>
public class ContractTemplateMatcherTests
{
    private static ContractTemplate Template(string pattern, bool isInstallment = true, int count = 9) =>
        new() { ContractNamePattern = pattern, IsInstallment = isInstallment, DefaultInstallmentCount = count };

    [Fact]
    public void Exact_contract_name_match_returns_its_template()
    {
        var template = Template("تجارت آفرینان تسنیم");

        var matched = ContractTemplateMatcher.Match("تجارت آفرینان تسنیم شماره قرارداد 12", [template]);

        Assert.Same(template, matched);
        Assert.True(matched!.IsInstallment);
    }

    [Fact]
    public void Arabic_kaf_and_yeh_variants_still_match()
    {
        // Pattern typed in Persian: «بیمه کار» (U+06CC yeh, U+06A9 keheh).
        var template = Template("\u0628\u06CC\u0645\u0647 \u06A9\u0627\u0631");
        // Export cell with Arabic forms: «شركت بيمه كار» (U+064A yeh, U+0643 kaf).
        const string exportCell = "\u0634\u0631\u0643\u062A \u0628\u064A\u0645\u0647 \u0643\u0627\u0631";

        Assert.Same(template, ContractTemplateMatcher.Match(exportCell, [template]));
    }

    [Fact]
    public void Zwnj_and_directional_marks_do_not_break_the_match()
    {
        var template = Template("تجارت آفرینان تسنیم");
        // ZWNJ around the word spaces, plus a ZWJ at the end — exactly what a copy-paste carries.
        const string exportCell = "تجارت \u200cآفرینان\u200c تسنیم\u200d";

        Assert.Same(template, ContractTemplateMatcher.Match(exportCell, [template]));
    }

    [Fact]
    public void Tatweel_inside_a_word_does_not_break_the_match()
    {
        var template = Template("\u0622\u0641\u0631\u06CC\u0646\u0627\u0646"); // آفرینان
        const string exportCell = "\u0622\u0641\u0640\u0631\u06CC\u0646\u0627\u0646"; // آفـرینان

        Assert.Same(template, ContractTemplateMatcher.Match(exportCell, [template]));
    }

    [Fact]
    public void Doubled_spaces_in_the_cell_do_not_break_the_match()
    {
        var template = Template("تجارت آفرینان تسنیم");

        Assert.Same(template, ContractTemplateMatcher.Match("تجارت  آفرینان   تسنیم", [template]));
    }

    [Fact]
    public void No_matching_pattern_returns_null()
    {
        var templates = new[] { Template("تجارت آفرینان تسنیم"), Template("اقساطی") };

        Assert.Null(ContractTemplateMatcher.Match("بیمهنامه نقدی پارسیان", templates));
    }

    [Fact]
    public void Blank_contract_name_returns_null_instead_of_throwing()
    {
        Assert.Null(ContractTemplateMatcher.Match("   ", [Template("تجارت آفرینان تسنیم")]));
        Assert.Null(ContractTemplateMatcher.Match(string.Empty, [Template("تجارت آفرینان تسنیم")]));
    }

    [Fact]
    public void Empty_or_whitespace_pattern_is_ignored_and_the_rest_still_match()
    {
        var empty = Template(string.Empty, isInstallment: true);
        var spaces = Template("   ", isInstallment: true);
        var real = Template("نقدی", isInstallment: false, count: 0);

        // A single-space pattern would "match" every name under the old contains-on-raw check.
        Assert.Same(real, ContractTemplateMatcher.Match("بیمهنامه نقدی پارسیان", [empty, spaces, Template(" "), real]));
    }

    [Fact]
    public void Callers_template_order_is_preserved_when_several_patterns_match()
    {
        var shortPattern = Template("تجارت", isInstallment: false, count: 0);
        var longPattern = Template("تجارت آفرینان تسنیم", isInstallment: true);

        // First incoming order: the general pattern wins even though it is less specific.
        Assert.Same(shortPattern, ContractTemplateMatcher.Match("تجارت آفرینان تسنیم", [shortPattern, longPattern]));
        // Reversed input order: the now-first template wins instead — matching never re-sorts.
        Assert.Same(longPattern, ContractTemplateMatcher.Match("تجارت آفرینان تسنیم", [longPattern, shortPattern]));
    }
}

using System.Globalization;
using Aqsat.Application.Numbering;
using Aqsat.Domain;
using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Infrastructure.Numbering;

/// <summary>docs/TASK-24-POLICY-NUMBER.md §2/§3 — everything the issuance form needs to render the
/// locked line/agency/year segments plus a suggested serial, without the form ever generating the
/// official number itself (that stays the insurer's).</summary>
/// <summary>One selectable code for the chosen line; <paramref name="IsDefault"/> marks the code
/// configured in «تنظیمات ← کدهای بیمه‌نامه» as the preselection.</summary>
public sealed record PolicyNumberLineCodeOption(string Code, string? Title, bool IsDefault);

public sealed record PolicyNumberSuggestion(
    string InsurerName,
    string Separator,
    string? LineCode,
    IReadOnlyList<PolicyNumberLineCodeOption> LineCodes,
    string? AgencyCode,
    int Year,
    string YearDisplay,
    int SerialLength,
    string SuggestedSerial,
    string? LastSerial,
    DateOnly? LastIssueDate,
    string? ComposedPreview,
    bool CanCompose);

public sealed class PolicyNumberSuggestionService(AppDbContext dbContext)
{
    private static readonly PersianCalendar Persian = new();

    public async Task<PolicyNumberSuggestion> GetSuggestionAsync(
        Guid agencyId, Guid insuranceLineId, DateOnly issueDate, CancellationToken ct)
    {
        await PolicyNumberDefaultsSeeder.EnsureAgencyDefaultsAsync(dbContext, agencyId, ct);

        var format = await dbContext.PolicyNumberFormats.AsNoTracking()
            .Where(f => f.IsActive)
            .FirstOrDefaultAsync(ct);

        var organization = await dbContext.Organizations.AsNoTracking().FirstAsync(o => o.Id == agencyId, ct);

        var year = Persian.GetYear(issueDate.ToDateTime(TimeOnly.MinValue));
        var yearDisplay = format is { YearDigits: 3 } ? (year % 1000).ToString("D3") : year.ToString("D4");

        // A line can hold several codes; the default one is the fallback (and what the form
        // preselects), the rest stay pickable — e.g. آتش‌سوزی for a building vs for inventory.
        List<PolicyNumberLineCodeOption> lineCodes = format is null
            ? []
            : await dbContext.InsuranceLineCodes.AsNoTracking()
                .Where(c => c.InsuranceLineId == insuranceLineId && c.IsActive && c.InsurerName == format.InsurerName)
                .OrderByDescending(c => c.IsDefault)
                .ThenBy(c => c.Code)
                .Select(c => new PolicyNumberLineCodeOption(c.Code, c.Title, c.IsDefault))
                .ToListAsync(ct);
        var lineCode = lineCodes.FirstOrDefault()?.Code;

        var serialLength = format?.SerialLength ?? 6;

        // docs/TASK-24-POLICY-NUMBER.md §3 — serial is shared across every line within the same
        // agency+year, never scoped to a single line. PnSerial stays a string (leading zeros), so
        // the numeric max is taken in memory rather than via a SQL CAST EF cannot translate anyway.
        // IgnoreQueryFilters: the unique index on (AgencyId, PolicyNumber) is NOT filtered, so a
        // soft-deleted policy keeps its serial consumed forever. Counting only live rows made the
        // suggestion re-propose a burned number, which the wizard would then reject at its very
        // last step (production incident 2026-10-12).
        var candidates = await dbContext.Policies.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(p => p.AgencyId == agencyId && p.PnIsParsed && p.PnYear == year && p.PnSerial != null)
            .Select(p => new { p.PnSerial, p.IssueDate })
            .ToListAsync(ct);

        string? lastSerial = null;
        DateOnly? lastIssueDate = null;
        var best = candidates
            .Select(c => (c.PnSerial, c.IssueDate, Numeric: int.TryParse(c.PnSerial, out var n) ? n : -1))
            .Where(c => c.Numeric >= 0)
            .OrderByDescending(c => c.Numeric)
            .FirstOrDefault();
        if (best.PnSerial is not null)
        {
            lastSerial = best.PnSerial;
            lastIssueDate = best.IssueDate;
        }

        var nextSerialNumber = (lastSerial is not null && int.TryParse(lastSerial, out var lastNumeric) ? lastNumeric : 0) + 1;
        var suggestedSerial = nextSerialNumber.ToString().PadLeft(serialLength, '0');

        var canCompose = format is not null && lineCode is not null && organization.AgencyCode is not null;
        var composedPreview = canCompose
            ? PolicyNumberParser.Compose(lineCode!, organization.AgencyCode!, year, suggestedSerial, format!)
            : null;

        return new PolicyNumberSuggestion(
            format?.InsurerName ?? PolicyNumberDefaultsSeeder.ParsianInsurer,
            format?.Separator ?? "/",
            lineCode,
            lineCodes,
            organization.AgencyCode,
            year,
            yearDisplay,
            serialLength,
            suggestedSerial,
            lastSerial,
            lastIssueDate,
            composedPreview,
            canCompose);
    }

    /// <summary>docs/TASK-24-POLICY-NUMBER.md §6 — non-blocking cross-checks, relevant only to the
    /// "ورود دستی شمارهٔ کامل" escape hatch (the structured form's segments are locked from this
    /// same data, so they can never disagree with it by construction).</summary>
    public async Task<IReadOnlyList<string>> CheckWarningsAsync(
        Guid agencyId, string policyNumber, Guid insuranceLineId, DateOnly issueDate, CancellationToken ct)
    {
        await PolicyNumberDefaultsSeeder.EnsureAgencyDefaultsAsync(dbContext, agencyId, ct);

        var format = await dbContext.PolicyNumberFormats.AsNoTracking().FirstOrDefaultAsync(f => f.IsActive, ct);
        if (format is null)
        {
            return [];
        }

        var parts = PolicyNumberParser.Parse(policyNumber, format);
        if (!parts.IsParsed)
        {
            return [];
        }

        var warnings = new List<string>();

        if (parts.LineCode is not null)
        {
            // A line may own several codes, so the code is accepted when it belongs to any of them.
            var ownerLineIds = await dbContext.InsuranceLineCodes.AsNoTracking()
                .Where(c => c.Code == parts.LineCode && c.InsurerName == format.InsurerName && c.IsActive)
                .Select(c => c.InsuranceLineId)
                .Distinct()
                .ToListAsync(ct);
            if (ownerLineIds.Count > 0 && !ownerLineIds.Contains(insuranceLineId))
            {
                var ownerName = await dbContext.InsuranceLines.AsNoTracking()
                    .Where(l => l.Id == ownerLineIds[0]).Select(l => l.NameFa).FirstOrDefaultAsync(ct);
                var selectedLineName = await dbContext.InsuranceLines.AsNoTracking()
                    .Where(l => l.Id == insuranceLineId).Select(l => l.NameFa).FirstOrDefaultAsync(ct);
                warnings.Add($"کد {parts.LineCode} متعلق به {ownerName} است ولی رشتهٔ انتخابی {selectedLineName} است.");
            }
        }

        var organization = await dbContext.Organizations.AsNoTracking().FirstAsync(o => o.Id == agencyId, ct);
        if (organization.AgencyCode is not null && parts.AgencyCode is not null && parts.AgencyCode != organization.AgencyCode)
        {
            warnings.Add("کد نمایندگی در شماره متفاوت است.");
        }

        var issueYear = Persian.GetYear(issueDate.ToDateTime(TimeOnly.MinValue));
        if (parts.Year is { } numberYear && numberYear != issueYear)
        {
            warnings.Add($"سال شماره {numberYear} است ولی تاریخ صدور {issueYear} است.");
        }

        return warnings;
    }
}

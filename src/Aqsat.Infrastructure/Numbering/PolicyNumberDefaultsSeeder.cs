using Aqsat.Domain;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Infrastructure.Numbering;

/// <summary>
/// docs/TASK-24-POLICY-NUMBER.md §9 steps 3 — Parsian's InsuranceLineCode/PolicyNumberFormat
/// defaults, shared by the one-time migration backfill job (Aqsat.Infrastructure.Jobs.
/// PolicyNumberBackfillJob) and the issuance form's number-suggestion endpoint, so an agency
/// created after the backfill ran still gets these lazily on first use.
/// </summary>
public static class PolicyNumberDefaultsSeeder
{
    public const string ParsianInsurer = "پارسیان";

    // Each line gets one default code; a line that needs more than one (بدنه/آتش‌سوزی depend on the
    // property or vehicle kind) is extended by the agency from «تنظیمات ← کدهای بیمه‌نامه», which is
    // now allowed to hold several codes per line.
    private static readonly (string LineCode, string InsuranceLineCode, string? Title)[] ParsianLineCodes =
    [
        ("1110", InsuranceLineSeeder.ThirdPartyCode, null),
        ("1120", "BADANEH", "بدنه — خودرو"),
        ("2210", "ATASH", "آتش‌سوزی — ساختمان"),
        ("3310", "MASOOLIYAT_KARFARMA", "مسئولیت کارفرما"),
    ];

    public static async Task EnsureAgencyDefaultsAsync(AppDbContext dbContext, Guid agencyId, CancellationToken ct)
    {
        var hasFormat = await dbContext.PolicyNumberFormats.AsNoTracking()
            .AnyAsync(f => f.InsurerName == ParsianInsurer, ct);
        if (!hasFormat)
        {
            dbContext.PolicyNumberFormats.Add(new PolicyNumberFormat
            {
                AgencyId = agencyId,
                InsurerName = ParsianInsurer,
                Pattern = "{line}/{agency}/{year}/{serial}",
                Separator = "/",
                LineCodeLength = 4,
                AgencyCodeLength = 6,
                YearDigits = 3,
                SerialLength = 6,
                IsStrict = false,
                IsActive = true,
            });
        }

        // IgnoreQueryFilters is deliberate: the soft-delete filter would hide a code the agency
        // deleted from «تنظیمات ← کدهای بیمه‌نامه», this lazy seeder would then insert the very same
        // (AgencyId, InsurerName, Code) again, and the unique index would turn that into a 500 on
        // the next list load — so the row could never really be deleted. A deleted default stays
        // deleted; re-adding it is the agency's explicit choice, not something a GET may undo.
        var existing = await dbContext.InsuranceLineCodes.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(c => c.InsurerName == ParsianInsurer)
            .Select(c => new { c.Code, c.InsuranceLineId })
            .ToListAsync(ct);
        var existingCodes = existing.Select(c => c.Code).ToHashSet();
        var existingLineIds = existing.Select(c => c.InsuranceLineId).ToHashSet();

        foreach (var (lineCode, insuranceLineCode, title) in ParsianLineCodes)
        {
            if (existingCodes.Contains(lineCode))
            {
                continue;
            }

            var insuranceLineId = await dbContext.InsuranceLines.AsNoTracking()
                .Where(l => l.Code == insuranceLineCode)
                .Select(l => l.Id)
                .FirstOrDefaultAsync(ct);
            if (insuranceLineId == Guid.Empty || existingLineIds.Contains(insuranceLineId))
            {
                continue;
            }

            dbContext.InsuranceLineCodes.Add(new InsuranceLineCode
            {
                AgencyId = agencyId,
                InsuranceLineId = insuranceLineId,
                InsurerName = ParsianInsurer,
                Code = lineCode,
                Title = title,
                IsDefault = true,
                IsActive = true,
            });
            existingCodes.Add(lineCode);
            existingLineIds.Add(insuranceLineId);
        }

        // Two requests can seed the same agency at once (the settings page loads the code list and
        // the format in parallel), and both would see "no defaults yet". The loser of that race must
        // not surface as a 500 for a write nobody asked for: detach only our own Added rows and let
        // the winner's rows stand. Scoped to InsuranceLineCode/PolicyNumberFormat so any other
        // pending change on the shared context is untouched.
        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (SqlExceptionHelper.IsDuplicateKey(ex))
        {
            foreach (var entry in dbContext.ChangeTracker.Entries()
                         .Where(e => e.State == EntityState.Added
                                     && e.Entity is InsuranceLineCode or PolicyNumberFormat)
                         .ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }
}

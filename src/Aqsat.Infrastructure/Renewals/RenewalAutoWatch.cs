using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Infrastructure.Renewals;

/// <summary>
/// Materialises <see cref="RenewalWatch"/> rows from the agency's own policies.
///
/// This used to live only inside <c>RenewalWatchJob</c> (a daily Hangfire job) with the window
/// <c>EndDate &gt;= today &amp;&amp; EndDate &lt;= today + leadDays</c>. Two production realities broke that:
/// (1) on shared hosting the app pool is idle for long stretches, so a daily job can miss the whole
/// 60-day window, and a policy that passes its end date is then excluded forever — it never gets a
/// watch, so «سررسید تمدید» only ever showed the hand-entered prospects; and (2) policies already
/// expired before the feature shipped were never backfilled at all.
///
/// The fix is to derive the list from the policies themselves at read time: the same helper is
/// called by the job (which still needs the rows for its SMS reminders) and by the controller's
/// List endpoint, so the screen is correct even when the job never ran. It is fully idempotent —
/// dedup key is the policy's own (customer, line, expiry) triple — and bounded to a recent window
/// so a first call cannot try to backfill years of history.
/// </summary>
public static class RenewalAutoWatch
{
    /// <summary>How far back an already-expired policy still counts as an actionable renewal. A
    /// third-party policy's renewal window is a year long; 120 days covers the practical "we missed
    /// it while the app was offline" case without turning the first page load into a full-history
    /// backfill.</summary>
    public const int ExpiredLookbackDays = 120;

    /// <summary>Creates every missing watch for <paramref name="agencyId"/> and returns how many.
    /// The caller is responsible for the tenant context (<c>AgencyContext.Current</c>) being set —
    /// both callers already operate inside one agency.</summary>
    public static async Task<int> EnsureAsync(
        AppDbContext dbContext, Guid agencyId, DateOnly today, CancellationToken ct = default)
    {
        // Serialize concurrent syncs for this agency. The list endpoint runs this on every page
        // load, so two overlapping requests could both read an empty dedup set and insert the same
        // watches — RenewalWatches has no unique index on the (customer, line, expiry) triple, so a
        // duplicate would not fail, it would silently double every renewal reminder. sp_getapplock
        // is the same primitive the startup migration uses; transaction-owned so it releases on
        // commit/rollback with no cleanup path anyone can forget.
        var ownsTransaction = dbContext.Database.CurrentTransaction is null;
        await using var transaction = ownsTransaction ? await dbContext.Database.BeginTransactionAsync(ct) : null;
        if (ownsTransaction)
        {
            await dbContext.Database.ExecuteSqlInterpolatedAsync(
                $"EXEC sp_getapplock @Resource = {$"RenewalAutoWatch:{agencyId}"}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;", ct);
        }

        var leadDays = await dbContext.OrgSettings.AsNoTracking()
            .Where(s => s.OrganizationId == agencyId)
            .Select(s => (int?)s.RenewalAutoWatchLeadDays)
            .FirstOrDefaultAsync(ct) ?? 60;

        var insurerName = await dbContext.Organizations.AsNoTracking()
            .Where(o => o.Id == agencyId)
            .Select(o => o.InsurerName)
            .FirstOrDefaultAsync(ct);

        var from = today.AddDays(-ExpiredLookbackDays);
        var to = today.AddDays(leadDays);

        // RLS already limits both reads to the active agency; AgencyId is carried explicitly so the
        // insert can never land in the wrong tenant if this ever runs without a request scope.
        var policies = await dbContext.Policies.AsNoTracking()
            .Where(p => p.Status == PolicyStatus.Active && p.EndDate >= from && p.EndDate <= to)
            .Select(p => new { p.CustomerId, p.InsuranceLineId, p.EndDate, p.MarketerId })
            .ToListAsync(ct);

        if (policies.Count == 0)
        {
            return 0;
        }

        // One read for the dedup set instead of an AnyAsync per policy — a busy agency has ~2,000
        // policies in a 150-day window and the per-policy query was the reason this could not be
        // called on a page load.
        var watched = await dbContext.RenewalWatches.AsNoTracking()
            .Where(w => w.AgencyId == agencyId)
            .Select(w => new { w.CustomerId, w.InsuranceLineId, w.CurrentExpiryDate })
            .ToListAsync(ct);
        var seen = watched
            .Select(w => (w.CustomerId, w.InsuranceLineId, w.CurrentExpiryDate))
            .ToHashSet();

        var created = 0;
        foreach (var policy in policies)
        {
            if (!seen.Add((policy.CustomerId, policy.InsuranceLineId, policy.EndDate)))
            {
                continue;
            }

            dbContext.RenewalWatches.Add(new RenewalWatch
            {
                AgencyId = agencyId,
                CustomerId = policy.CustomerId,
                InsuranceLineId = policy.InsuranceLineId,
                CurrentInsurer = insurerName,
                CurrentExpiryDate = policy.EndDate,
                NotifyDaysBefore = 2,
                MarketerId = policy.MarketerId,
                Status = RenewalWatchStatus.Watching,
            });
            created++;
        }

        if (created == 0)
        {
            return 0;
        }

        try
        {
            await dbContext.SaveChangesAsync(ct);
            if (transaction is not null)
            {
                await transaction.CommitAsync(ct);
            }
        }
        catch (DbUpdateException)
        {
            // Another instance won the race for the same rows (the job and a page load can run at
            // the same moment). Duplicate is success here — the same "idempotent insert" rule the
            // payment recording follows (CLAUDE.md rule 24). Detach so the caller's next SaveChanges
            // does not retry the same batch.
            foreach (var entry in dbContext.ChangeTracker.Entries()
                         .Where(e => e.State != EntityState.Unchanged).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }

        return created;
    }
}

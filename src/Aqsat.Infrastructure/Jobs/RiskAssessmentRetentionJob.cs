using Aqsat.Application.Common;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Aqsat.Infrastructure.Jobs;

/// <summary>
/// Keeps RiskAssessments from filling the database again: deletes snapshots older than
/// Risk:AssessmentRetentionDays (default 60 days; the trend chart reads the same 60). Never deletes a
/// customer's latest assessment (the dashboard and high-risk views read it), nor any assessment
/// a RiskWarning or ManualReview still references (their FK is Restrict). Hard delete is the
/// point — soft-deleted rows would keep the disk problem the retention exists to prevent, the
/// same housekeeping pattern MetricsSamplerJob.PruneAsync uses for telemetry. Runs daily at 02:00,
/// one hour after the nightly assessment.
/// </summary>
public sealed class RiskAssessmentRetentionJob(
    AppDbContext dbContext,
    IConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<RiskAssessmentRetentionJob> logger)
{
    public const string RetentionDaysKey = "Risk:AssessmentRetentionDays";
    public const int DefaultRetentionDays = 60;

    public async Task RunAsync(CancellationToken ct = default)
    {
        var retentionDays = configuration.GetValue(RetentionDaysKey, DefaultRetentionDays);
        if (retentionDays < 1)
        {
            logger.LogWarning(
                "{Key}={RetentionDays} is invalid; using the default of {DefaultRetentionDays} days",
                RetentionDaysKey, retentionDays, DefaultRetentionDays);
            retentionDays = DefaultRetentionDays;
        }

        var cutoff = timeProvider.GetUtcNow().AddDays(-retentionDays);

        var agencyIds = await dbContext.Organizations
            .AsNoTracking()
            .Where(o => o.Level == OrganizationLevel.Agency)
            .Select(o => o.Id)
            .ToListAsync(ct);

        var totalDeleted = 0;
        foreach (var agencyId in agencyIds)
        {
            // RLS: each agency's rows are only visible once the scope matches.
            using var _ = AgencyContext.BeginScope(agencyId);

            totalDeleted += await dbContext.RiskAssessments
                .IgnoreQueryFilters()
                .Where(a => a.CalculatedAt < cutoff)
                .Where(a => !dbContext.RiskWarnings.Any(w => w.AssessmentId == a.Id))
                .Where(a => !dbContext.ManualReviews.Any(r => r.AssessmentId == a.Id))
                .Where(a => !dbContext.RiskAssessments.Any(b =>
                    b.CustomerId == a.CustomerId && b.CalculatedAt > a.CalculatedAt))
                .ExecuteDeleteAsync(ct);

            dbContext.ChangeTracker.Clear();
        }

        if (totalDeleted > 0)
        {
            logger.LogInformation(
                "Risk assessment retention deleted {Deleted} assessments older than {Cutoff:o} ({RetentionDays} days)",
                totalDeleted, cutoff, retentionDays);
        }
    }
}

using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Aqsat.Infrastructure.Risk;

/// <summary>
/// Hangfire target for <see cref="RiskAssessmentTrigger"/>. Runs outside the HTTP request, in its
/// own DI scope, so it restores the agency RLS scope explicitly before the service reads anything.
/// Any failure is logged, never thrown into Hangfire's retry loop for forever (a declined/customer
/// missing outcome is a no-op; a database blip is caught and left to the monthly job).
/// </summary>
public sealed class RiskAssessmentEventJob(
    AppDbContext dbContext,
    RiskAssessmentService assessmentService,
    ILogger<RiskAssessmentEventJob> logger)
{
    public async Task RunAsync(
        Guid agencyId, Guid customerId, Guid userId, string userDisplayName, string reason)
    {
        using var _ = AgencyContext.BeginScope(agencyId);
        try
        {
            await assessmentService.AssessAsync(
                customerId, RiskAssessmentSource.Scheduled, userId, userDisplayName);
        }
        catch (RiskAssessmentException ex)
        {
            logger.LogWarning(ex,
                "Automatic risk assessment skipped customer {CustomerId} after {Reason}: {Message}",
                customerId, reason, ex.Message);
        }
        catch (Exception ex)
        {
            // A failed SaveChanges can leave half-tracked entities behind; clear them so nothing
            // else in the job scope sees a poisoned context.
            dbContext.ChangeTracker.Clear();
            logger.LogWarning(ex,
                "Automatic risk assessment failed for customer {CustomerId} after {Reason}; the monthly run will refresh it",
                customerId, reason);
        }
    }
}

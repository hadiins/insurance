using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Aqsat.Infrastructure.Risk;

/// <summary>
/// Event-driven risk refresh: a payment, a bounced cheque or a finalized policy changes the
/// customer's risk features right away, so the snapshot does not wait for the monthly scheduled
/// run. The assessment runs AFTER the business transaction is committed: a failure here is
/// logged, never allowed to roll back or fail the payment/issuance the operator just completed
/// (the monthly job is the safety net for a missed refresh).
/// </summary>
public sealed class RiskAssessmentTrigger(
    AppDbContext dbContext,
    RiskAssessmentService assessmentService,
    ILogger<RiskAssessmentTrigger> logger)
{
    public async Task TryAssessAsync(
        Guid customerId,
        Guid userId,
        string userDisplayName,
        string reason,
        CancellationToken ct = default)
    {
        try
        {
            await assessmentService.AssessAsync(
                customerId, RiskAssessmentSource.Scheduled, userId, userDisplayName, ct);
        }
        catch (RiskAssessmentException ex)
        {
            logger.LogWarning(ex, "Automatic risk assessment skipped customer {CustomerId} after {Reason}: {Message}",
                customerId, reason, ex.Message);
        }
        catch (Exception ex)
        {
            // A failed SaveChanges can leave half-tracked entities in the shared request context;
            // clear them so the controller's response path is not poisoned.
            dbContext.ChangeTracker.Clear();
            logger.LogWarning(ex, "Automatic risk assessment failed for customer {CustomerId} after {Reason}",
                customerId, reason);
        }
    }
}

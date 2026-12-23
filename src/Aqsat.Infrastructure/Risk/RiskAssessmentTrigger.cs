using Aqsat.Infrastructure.Persistence;
using Hangfire;
using Microsoft.Extensions.Logging;

namespace Aqsat.Infrastructure.Risk;

/// <summary>
/// Event-driven risk refresh: a payment, a bounced cheque or a finalized policy changes the
/// customer's risk features right away, so the snapshot does not wait for the monthly scheduled
/// run. The assessment is QUEUED (Hangfire) rather than awaited inside the request: it adds
/// hundreds of milliseconds to payment/finalize responses, and a failure there must never fail the
/// business operation the operator just completed. The queued job logs any failure, and the
/// monthly job remains the safety net for a missed refresh.
/// </summary>
public sealed class RiskAssessmentTrigger(
    ILogger<RiskAssessmentTrigger> logger)
{
    public Task TryAssessAsync(
        Guid customerId,
        Guid userId,
        string userDisplayName,
        string reason,
        CancellationToken ct = default)
    {
        var agencyId = AgencyContext.Current;
        if (agencyId is null)
        {
            logger.LogWarning(
                "Automatic risk assessment skipped customer {CustomerId} after {Reason}: agency scope is not set",
                customerId, reason);
            return Task.CompletedTask;
        }

        try
        {
            BackgroundJob.Enqueue<RiskAssessmentEventJob>(job => job.RunAsync(
                agencyId.Value, customerId, userId, userDisplayName, reason));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Could not enqueue automatic risk assessment for customer {CustomerId} after {Reason}; the monthly run will refresh it",
                customerId, reason);
        }

        return Task.CompletedTask;
    }
}

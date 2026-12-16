using Aqsat.Application.Sms;
using Aqsat.Infrastructure.ApiIr;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aqsat.Infrastructure.Sms;

/// <summary>
/// The single ISmsSender every consumer injects; the configured <c>Sms:Provider</c> decides which
/// upstream panel actually delivers. Resolved per call, so a config reload (or an override in
/// tests) switches providers without rebuilding the container. When <c>Sms:FallbackProvider</c> is
/// set, a send the primary definitely did not deliver is retried once on the fallback; an
/// ambiguous outcome is never retried, since that could deliver the same SMS twice.
/// </summary>
public sealed class SmsSenderRouter(
    ApiIrSmsSender apiIr,
    ParsGreenSmsSender parsGreen,
    IOptions<SmsOptions> options,
    ILogger<SmsSenderRouter> logger) : ISmsSender
{
    public Task<bool> SendAsync(string mobile, string text, Guid agencyId, CancellationToken ct = default) =>
        RouteAsync(mobile, text, provider => provider == SmsProvider.ParsGreen
            ? parsGreen.SendWithOutcomeAsync(mobile, text, agencyId, ct)
            : ToOutcomeAsync(apiIr.SendAsync(mobile, text, agencyId, ct)));

    public Task<bool> SendOtpAsync(string mobile, string code, Guid agencyId, CancellationToken ct = default) =>
        RouteAsync(mobile, code, provider => provider == SmsProvider.ParsGreen
            ? parsGreen.SendWithOutcomeAsync(mobile, code, agencyId, ct)
            : ToOutcomeAsync(apiIr.SendOtpAsync(mobile, code, agencyId, ct)));

    private async Task<bool> RouteAsync(string mobile, string text, Func<SmsProvider, Task<SmsSendOutcome>> send)
    {
        if (string.IsNullOrWhiteSpace(mobile) || string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var primary = options.Value.Provider;
        var outcome = await send(primary);
        if (outcome == SmsSendOutcome.Sent)
        {
            return true;
        }

        if (options.Value.FallbackProvider is not { } fallback || fallback == primary)
        {
            return false;
        }

        if (outcome == SmsSendOutcome.Ambiguous)
        {
            logger.LogWarning(
                "SMS via {Primary} has an unknown outcome; not failing over to {Fallback} to avoid a duplicate",
                primary, fallback);
            return false;
        }

        logger.LogWarning("SMS via {Primary} failed; failing over to {Fallback}", primary, fallback);
        return await send(fallback) == SmsSendOutcome.Sent;
    }

    private static async Task<SmsSendOutcome> ToOutcomeAsync(Task<bool> send) =>
        await send ? SmsSendOutcome.Sent : SmsSendOutcome.Failed;
}

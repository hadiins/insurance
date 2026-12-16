using Aqsat.Application.Sms;
using Aqsat.Infrastructure.ApiIr;
using Microsoft.Extensions.Options;

namespace Aqsat.Infrastructure.Sms;

/// <summary>
/// The single ISmsSender every consumer injects; the configured <c>Sms:Provider</c> decides which
/// upstream panel actually delivers. Resolved per call, so a config reload (or an override in
/// tests) switches providers without rebuilding the container.
/// </summary>
public sealed class SmsSenderRouter(
    ApiIrSmsSender apiIr,
    ParsGreenSmsSender parsGreen,
    IOptions<SmsOptions> options) : ISmsSender
{
    public Task<bool> SendAsync(string mobile, string text, Guid agencyId, CancellationToken ct = default) =>
        Active().SendAsync(mobile, text, agencyId, ct);

    public Task<bool> SendOtpAsync(string mobile, string code, Guid agencyId, CancellationToken ct = default) =>
        Active().SendOtpAsync(mobile, code, agencyId, ct);

    private ISmsSender Active() =>
        options.Value.Provider == SmsProvider.ParsGreen ? parsGreen : apiIr;
}

using System.Security.Cryptography;
using System.Text;
using Aqsat.Application.Auth;
using Aqsat.Application.Sms;
using Microsoft.Extensions.Caching.Memory;

namespace Aqsat.Infrastructure.Security;

/// <summary>5-minute single-use code in the memory cache, burned after five wrong guesses, and no
/// resend within a minute so a leaked password cannot run up the agency's SMS bill.</summary>
public sealed class LoginOtpService(ISmsSender smsSender, IMemoryCache cache, TimeProvider timeProvider) : ILoginOtpService
{
    private static readonly TimeSpan Expiry = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ResendCooldown = TimeSpan.FromMinutes(1);
    private const int MaxFailedAttempts = 5;

    public async Task<LoginOtpSendResult> SendAsync(Guid userId, string mobile, Guid agencyId, CancellationToken ct = default)
    {
        var key = CacheKey(userId);
        var now = timeProvider.GetUtcNow();
        if (cache.TryGetValue(key, out PendingCode? pending) && pending is not null && now - pending.IssuedAt < ResendCooldown)
        {
            return LoginOtpSendResult.AlreadyPending;
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        if (!await smsSender.SendOtpAsync(mobile, code, agencyId, ct))
        {
            return LoginOtpSendResult.Failed;
        }

        cache.Set(key, new PendingCode(code, now), Expiry);
        return LoginOtpSendResult.Sent;
    }

    public bool Verify(Guid userId, string code)
    {
        var key = CacheKey(userId);
        if (!cache.TryGetValue(key, out PendingCode? pending) || pending is null)
        {
            return false;
        }

        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(pending.Code), Encoding.UTF8.GetBytes(code)))
        {
            if (Interlocked.Increment(ref pending.FailedAttempts) >= MaxFailedAttempts)
            {
                cache.Remove(key);
            }
            return false;
        }

        cache.Remove(key);
        return true;
    }

    private static string CacheKey(Guid userId) => $"login-otp:{userId}";

    private sealed class PendingCode(string code, DateTimeOffset issuedAt)
    {
        public string Code { get; } = code;
        public DateTimeOffset IssuedAt { get; } = issuedAt;
        public int FailedAttempts;
    }
}

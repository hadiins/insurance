using Aqsat.Application.Auth;
using Aqsat.Application.Sms;
using Aqsat.Infrastructure.Security;
using Microsoft.Extensions.Caching.Memory;

namespace Aqsat.UnitTests.Auth;

public class LoginOtpServiceTests
{
    private static LoginOtpService Create(FakeSmsSender sender) =>
        new(sender, new MemoryCache(new MemoryCacheOptions()), TimeProvider.System);

    [Fact]
    public async Task Five_wrong_guesses_burn_the_code()
    {
        var sender = new FakeSmsSender();
        var service = Create(sender);
        var userId = Guid.NewGuid();

        Assert.Equal(LoginOtpSendResult.Sent, await service.SendAsync(userId, "09120000000", Guid.Empty));
        var wrong = sender.LastCode == "000000" ? "111111" : "000000";
        for (var i = 0; i < 5; i++)
        {
            Assert.False(service.Verify(userId, wrong));
        }

        Assert.False(service.Verify(userId, sender.LastCode));
    }

    [Fact]
    public async Task A_resend_within_the_cooldown_sends_nothing_and_the_code_is_single_use()
    {
        var sender = new FakeSmsSender();
        var service = Create(sender);
        var userId = Guid.NewGuid();

        Assert.Equal(LoginOtpSendResult.Sent, await service.SendAsync(userId, "09120000000", Guid.Empty));
        var code = sender.LastCode;
        Assert.Equal(LoginOtpSendResult.AlreadyPending, await service.SendAsync(userId, "09120000000", Guid.Empty));
        Assert.Equal(1, sender.Count);

        Assert.True(service.Verify(userId, code));
        Assert.False(service.Verify(userId, code));
    }

    [Fact]
    public async Task A_failed_sms_caches_no_code()
    {
        var sender = new FakeSmsSender { Succeed = false };
        var service = Create(sender);
        var userId = Guid.NewGuid();

        Assert.Equal(LoginOtpSendResult.Failed, await service.SendAsync(userId, "09120000000", Guid.Empty));
        Assert.False(service.Verify(userId, sender.LastCode));
    }

    private sealed class FakeSmsSender : ISmsSender
    {
        public bool Succeed { get; init; } = true;
        public int Count { get; private set; }
        public string LastCode { get; private set; } = "";

        public Task<bool> SendAsync(string mobile, string text, Guid agencyId, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<bool> SendOtpAsync(string mobile, string code, Guid agencyId, CancellationToken ct = default)
        {
            Count++;
            LastCode = code;
            return Task.FromResult(Succeed);
        }
    }
}

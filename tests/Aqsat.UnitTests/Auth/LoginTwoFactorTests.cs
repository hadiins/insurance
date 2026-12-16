using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Application.Sms;
using Aqsat.Domain;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Aqsat.UnitTests.Auth;

/// <summary>Opt-in two-step login: password, then an SMS code to the user's own mobile, with an
/// optional 30-day trusted device that is never usable as a session token.</summary>
[Collection(TestCollections.Api3)]
public class LoginTwoFactorTests
{
    private readonly RecordingSmsSender _smsSender = new();
    private readonly WebApplicationFactory<Program> _factory;

    public LoginTwoFactorTests(Api3Factory factory)
    {
        _factory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<ISmsSender>(_smsSender)));
    }

    [Fact]
    public async Task Agency_with_two_factor_requires_the_sms_code_then_trusts_the_remembered_device()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api3);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await EnableTwoFactorAsync(seedContext, fixture.AgencyAId);
        var mobile = fixture.AgencyOnlyStaffMobile;
        var password = DevSeeder.SeededUserPassword;
        var client = _factory.CreateClient();

        var first = await PostLoginAsync(client, new LoginRequest(mobile, password));
        Assert.True(first.TwoFactorRequired);
        Assert.Null(first.Token);
        Assert.Equal(mobile, _smsSender.LastMobile);
        var code = _smsSender.LastCode;

        var wrong = await client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest(mobile, password, OtpCode: code == "000000" ? "111111" : "000000"));
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);

        var verified = await PostLoginAsync(client,
            new LoginRequest(mobile, password, OtpCode: ToPersianDigits(code), RememberDevice: true));
        Assert.False(verified.TwoFactorRequired);
        Assert.NotNull(verified.Token);
        Assert.NotNull(verified.TrustedDeviceToken);

        var replay = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(mobile, password, OtpCode: code));
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        var session = _factory.CreateClient();
        session.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", verified.Token);
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/auth/me")).StatusCode);

        var deviceAsBearer = _factory.CreateClient();
        deviceAsBearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", verified.TrustedDeviceToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await deviceAsBearer.GetAsync("/api/auth/me")).StatusCode);

        var smsCount = _smsSender.Count;
        var trusted = await PostLoginAsync(client,
            new LoginRequest(mobile, password, TrustedDeviceToken: verified.TrustedDeviceToken));
        Assert.False(trusted.TwoFactorRequired);
        Assert.NotNull(trusted.Token);
        Assert.Equal(smsCount, _smsSender.Count);
    }

    [Fact]
    public async Task Without_the_setting_login_returns_a_token_and_sends_no_sms()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api3);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        var client = _factory.CreateClient();

        var response = await PostLoginAsync(client, new LoginRequest(fixture.AgencyOnlyStaffMobile, DevSeeder.SeededUserPassword));

        Assert.False(response.TwoFactorRequired);
        Assert.NotNull(response.Token);
        Assert.Equal(0, _smsSender.Count);
    }

    private static async Task EnableTwoFactorAsync(AppDbContext context, Guid agencyId)
    {
        var settings = await context.OrgSettings.FirstOrDefaultAsync(s => s.OrganizationId == agencyId);
        if (settings is null)
        {
            settings = new OrgSettings { OrganizationId = agencyId };
            context.OrgSettings.Add(settings);
        }

        settings.LoginTwoFactorEnabled = true;
        await context.SaveChangesAsync();
    }

    private static async Task<LoginResponse> PostLoginAsync(HttpClient client, LoginRequest request)
    {
        var response = await client.PostAsJsonAsync("/api/auth/login", request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
    }

    private static string ToPersianDigits(string value) =>
        string.Concat(value.Select(c => char.IsAsciiDigit(c) ? (char)('۰' + (c - '0')) : c));

    private sealed class RecordingSmsSender : ISmsSender
    {
        private readonly List<(string Mobile, string Code)> _otps = [];

        public int Count
        {
            get { lock (_otps) return _otps.Count; }
        }

        public string LastMobile
        {
            get { lock (_otps) return _otps[^1].Mobile; }
        }

        public string LastCode
        {
            get { lock (_otps) return _otps[^1].Code; }
        }

        public Task<bool> SendAsync(string mobile, string text, Guid agencyId, CancellationToken ct = default) =>
            Task.FromResult(true);

        public Task<bool> SendOtpAsync(string mobile, string code, Guid agencyId, CancellationToken ct = default)
        {
            lock (_otps)
            {
                _otps.Add((mobile, code));
            }
            return Task.FromResult(true);
        }
    }
}

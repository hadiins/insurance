using System.Net;
using System.Text;
using System.Text.Json;
using Aqsat.Application.Bale;
using Aqsat.Domain;
using Aqsat.Infrastructure.Bale;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aqsat.UnitTests.Bale;

/// <summary>Bale bot tokens contain a colon (59522770:ABC...). A relative URI starting with
/// "bot{token}" used to be parsed with "bot59522770" as its scheme, so enabling the agency's
/// Bale panel failed with 500 NotSupportedException before setWebhook ever reached Bale.</summary>
[Collection(TestCollections.Base)]
public class BaleClientTests
{
    private const string Token = "59522770:ABCdef_123-xyz";

    [Fact]
    public async Task SetWebhook_uses_the_absolute_bot_path_when_the_token_contains_a_colon()
    {
        await using var context = TestDbContextFactory.Create();
        var agencyId = await EnableBaleAsync(context);
        var handler = new RecordingHandler();
        var client = BuildClient(context, handler);

        var wired = await client.SetWebhookAsync(
            agencyId, "https://ins2.runasp.net/api/bale/webhook/opaque-token");

        Assert.Equal(BaleWebhookResult.Ok, wired);
        Assert.Equal($"https://tapi.bale.ai/bot{Token}/setWebhook", handler.LastUri!.AbsoluteUri);
        var body = JsonDocument.Parse(handler.LastRequestBody!).RootElement;
        Assert.Equal("https://ins2.runasp.net/api/bale/webhook/opaque-token", body.GetProperty("url").GetString());
    }

    [Fact]
    public async Task SendMessage_uses_the_absolute_bot_path_when_the_token_contains_a_colon()
    {
        await using var context = TestDbContextFactory.Create();
        var agencyId = await EnableBaleAsync(context);
        var handler = new RecordingHandler();
        var client = BuildClient(context, handler);

        var sent = await client.SendTextAsync(agencyId, 123456789, "سلام");

        Assert.True(sent);
        Assert.Equal($"https://tapi.bale.ai/bot{Token}/sendMessage", handler.LastUri!.AbsoluteUri);
    }

    [Fact]
    public async Task SetWebhook_rejects_an_http_url_without_calling_bale()
    {
        await using var context = TestDbContextFactory.Create();
        var agencyId = await EnableBaleAsync(context);
        var handler = new RecordingHandler();
        var client = BuildClient(context, handler);

        var wired = await client.SetWebhookAsync(
            agencyId, "http://ins2.runasp.net/api/bale/webhook/opaque-token");

        Assert.Equal(BaleWebhookResult.Rejected, wired);
        Assert.Null(handler.LastUri);
    }

    [Fact]
    public async Task SetWebhook_reports_a_network_failure_separately_from_a_rejected_token()
    {
        await using var context = TestDbContextFactory.Create();
        var agencyId = await EnableBaleAsync(context);
        var handler = new RecordingHandler(throwException: new HttpRequestException(
            "The SSL connection could not be established, see inner exception."));
        var logger = new RecordingLogger<BaleClient>();
        var client = BuildClient(context, handler, logger);

        var wired = await client.SetWebhookAsync(
            agencyId, "https://ins2.runasp.net/api/bale/webhook/opaque-token");

        Assert.Equal(BaleWebhookResult.NetworkFailure, wired);
        var log = Assert.Single(logger.Messages);
        Assert.Contains("خطای اتصال", log);
        Assert.DoesNotContain(Token, log);
    }

    [Fact]
    public async Task Failed_bale_response_is_logged_with_its_description_and_never_with_the_token()
    {
        await using var context = TestDbContextFactory.Create();
        var agencyId = await EnableBaleAsync(context);
        var handler = new RecordingHandler(
            HttpStatusCode.BadRequest,
            """{"ok":false,"error_code":400,"description":"Bad Request: url: must use https protocol."}""");
        var logger = new RecordingLogger<BaleClient>();
        var client = BuildClient(context, handler, logger);

        var wired = await client.SetWebhookAsync(
            agencyId, "https://ins2.runasp.net/api/bale/webhook/opaque-token");

        Assert.Equal(BaleWebhookResult.Rejected, wired);
        var log = Assert.Single(logger.Messages);
        Assert.Contains("must use https protocol", log);
        Assert.Contains("400", log);
        Assert.DoesNotContain(Token, log);
    }

    private static async Task<Guid> EnableBaleAsync(AppDbContext context)
    {
        var (agencyA, _) = await DevSeeder.SeedTwoAgenciesAsync(context);
        AgencyContext.Current = agencyA.AgencyId;

        var settings = await context.OrgSettings
            .FirstOrDefaultAsync(s => s.OrganizationId == agencyA.AgencyId);
        if (settings is null)
        {
            settings = new OrgSettings { OrganizationId = agencyA.AgencyId };
            context.OrgSettings.Add(settings);
        }
        settings.BaleEnabled = true;
        settings.BaleModuleEnabled = true;
        settings.BaleBotToken = Token;
        await context.SaveChangesAsync();
        return agencyA.AgencyId;
    }

    private static BaleClient BuildClient(
        AppDbContext context, HttpMessageHandler handler, ILogger<BaleClient>? logger = null)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://tapi.bale.ai") };
        return new BaleClient(http, context, logger ?? NullLogger<BaleClient>.Instance);
    }

    private sealed class RecordingHandler(
        HttpStatusCode statusCode = HttpStatusCode.OK,
        string jsonBody = """{"ok":true}""",
        Exception? throwException = null) : HttpMessageHandler
    {
        public Uri? LastUri { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (throwException is not null)
            {
                throw throwException;
            }
            LastUri = request.RequestUri;
            LastRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(jsonBody, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}

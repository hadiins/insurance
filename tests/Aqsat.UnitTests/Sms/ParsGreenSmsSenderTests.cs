using System.Net;
using System.Text;
using Aqsat.Domain;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.Infrastructure.Sms;
using Aqsat.UnitTests.DataModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Aqsat.UnitTests.Sms;

/// <summary>
/// Locks the ParsGreen SOAP contract ported from the vendor sample folder (SOAP/SOAP C#):
/// endpoint, SOAPAction, request element names, the "1 = sent" status code, per-mobile ref
/// string, and the agency-signature-over-platform-key rule — all without a real network call.
/// </summary>
[Collection(TestCollections.Base)]
public class ParsGreenSmsSenderTests
{
    [Fact]
    public async Task A_status_code_of_1_means_sent_and_the_envelope_matches_the_vendor_proxy()
    {
        await using var context = TestDbContextFactory.Create();
        var (agencyA, _) = await DevSeeder.SeedTwoAgenciesAsync(context);
        AgencyContext.Current = agencyA.AgencyId;

        var handler = new SoapRecordingHandler(SuccessEnvelope());
        var sender = BuildSender(context, handler, apiKey: "PLATFORM-KEY");

        var sent = await sender.SendAsync("09121234567", "متن آزمایشی", agencyA.AgencyId);

        Assert.True(sent);
        Assert.Equal("/api/SendSMS.asmx", handler.LastRequestPath);
        Assert.Equal("\"http://ParsGreen.com/Send\"", handler.LastSoapAction);

        var body = handler.LastRequestBody!;
        Assert.Contains("<signature>PLATFORM-KEY</signature>", body);
        Assert.Contains("<toMobile>09121234567</toMobile>", body);
        Assert.Contains("<smsBody>متن آزمایشی</smsBody>", body);
        Assert.Contains("<retStr", body);
        Assert.Contains("http://ParsGreen.com/", body);
    }

    [Fact]
    public async Task A_non_1_status_code_is_a_failure_even_though_the_envelope_arrived()
    {
        await using var context = TestDbContextFactory.Create();
        var (agencyA, _) = await DevSeeder.SeedTwoAgenciesAsync(context);
        AgencyContext.Current = agencyA.AgencyId;

        // 8 = insufficient credit in the vendor's own status table.
        var handler = new SoapRecordingHandler(Envelope(resultCode: "8", retStr: "09121234567;1;"));
        var sender = BuildSender(context, handler, apiKey: "PLATFORM-KEY");

        var sent = await sender.SendAsync("09121234567", "متن آزمایشی", agencyA.AgencyId);

        Assert.False(sent);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task The_agencys_own_signature_wins_over_the_platform_key()
    {
        await using var context = TestDbContextFactory.Create();
        var (agencyA, _) = await DevSeeder.SeedTwoAgenciesAsync(context);
        AgencyContext.Current = agencyA.AgencyId;

        context.OrgSettings.Add(new OrgSettings { OrganizationId = agencyA.AgencyId, SmsApiKey = "AGENCY-SIGNATURE" });
        await context.SaveChangesAsync();

        var handler = new SoapRecordingHandler(SuccessEnvelope());
        var sender = BuildSender(context, handler, apiKey: "PLATFORM-KEY");

        var sent = await sender.SendAsync("09121234567", "متن آزمایشی", agencyA.AgencyId);

        Assert.True(sent);
        Assert.Contains("<signature>AGENCY-SIGNATURE</signature>", handler.LastRequestBody!);
        Assert.DoesNotContain("PLATFORM-KEY", handler.LastRequestBody!);
    }

    [Fact]
    public async Task With_no_signature_anywhere_the_message_fails_closed_without_a_network_call()
    {
        await using var context = TestDbContextFactory.Create();
        var (agencyA, _) = await DevSeeder.SeedTwoAgenciesAsync(context);
        AgencyContext.Current = agencyA.AgencyId;

        var handler = new SoapRecordingHandler(SuccessEnvelope());
        var sender = BuildSender(context, handler, apiKey: "");

        var sent = await sender.SendAsync("09121234567", "متن آزمایشی", agencyA.AgencyId);

        Assert.False(sent);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task An_http_error_is_a_failure_not_an_exception()
    {
        await using var context = TestDbContextFactory.Create();
        var (agencyA, _) = await DevSeeder.SeedTwoAgenciesAsync(context);
        AgencyContext.Current = agencyA.AgencyId;

        var handler = new SoapRecordingHandler(SuccessEnvelope(), HttpStatusCode.InternalServerError);
        var sender = BuildSender(context, handler, apiKey: "PLATFORM-KEY");

        var sent = await sender.SendAsync("09121234567", "متن آزمایشی", agencyA.AgencyId);

        Assert.False(sent);
    }

    private static ParsGreenSmsSender BuildSender(AppDbContext context, HttpMessageHandler handler, string apiKey)
    {
        var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://login.parsgreen.com/api/SendSMS.asmx"),
        };
        var options = Options.Create(new SmsOptions
        {
            Provider = Aqsat.Application.Sms.SmsProvider.ParsGreen,
            ParsGreen = new ParsGreenOptions
            {
                BaseUrl = "https://login.parsgreen.com/api/SendSMS.asmx",
                ApiKey = apiKey,
            },
        });
        return new ParsGreenSmsSender(
            httpClient, context, options, NullLogger<ParsGreenSmsSender>.Instance);
    }

    private static string SuccessEnvelope() => Envelope(resultCode: "1", retStr: "09121234567;0;21654513");

    private static string Envelope(string resultCode, string retStr) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
          <soap:Body>
            <SendResponse xmlns="http://ParsGreen.com/">
              <SendResult>{resultCode}</SendResult>
              <retStr>{retStr}</retStr>
            </SendResponse>
          </soap:Body>
        </soap:Envelope>
        """;

    private sealed class SoapRecordingHandler(string responseBody, HttpStatusCode statusCode = HttpStatusCode.OK)
        : HttpMessageHandler
    {
        public string? LastRequestPath { get; private set; }
        public string? LastRequestBody { get; private set; }
        public string? LastSoapAction { get; private set; }
        public int CallCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            LastRequestPath = request.RequestUri!.AbsolutePath;
            LastRequestBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            LastSoapAction = request.Headers.TryGetValues("SOAPAction", out var values)
                ? string.Join(" ", values)
                : null;

            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "text/xml"),
            };
        }
    }
}

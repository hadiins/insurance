using System.Net;
using System.Text;
using Aqsat.Application.ApiIr;
using Aqsat.Application.Sms;
using Aqsat.Infrastructure.ApiIr;
using Aqsat.Infrastructure.Sms;
using Aqsat.UnitTests.DataModel;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Aqsat.UnitTests.Sms;

[Collection(TestCollections.Base)]
public class SmsSenderRouterTests
{
    [Fact]
    public async Task A_definite_rejection_fails_over_to_the_fallback_panel()
    {
        var (router, handler, apiIr) = Build(Envelope("8"), SmsProvider.ApiIr);

        Assert.True(await router.SendAsync("09121234567", "متن", Guid.Empty));
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(1, apiIr.SendCount);
    }

    [Fact]
    public async Task An_unreadable_reply_is_ambiguous_and_never_fails_over()
    {
        var (router, handler, apiIr) = Build("not xml", SmsProvider.ApiIr);

        Assert.False(await router.SendAsync("09121234567", "متن", Guid.Empty));
        Assert.Equal(1, handler.CallCount);
        Assert.Equal(0, apiIr.SendCount);
    }

    [Fact]
    public async Task Without_a_fallback_a_rejection_is_just_a_failure()
    {
        var (router, _, apiIr) = Build(Envelope("8"), fallback: null);

        Assert.False(await router.SendAsync("09121234567", "متن", Guid.Empty));
        Assert.Equal(0, apiIr.SendCount);
    }

    [Fact]
    public async Task A_primary_success_never_touches_the_fallback()
    {
        var (router, _, apiIr) = Build(Envelope("1"), SmsProvider.ApiIr);

        Assert.True(await router.SendAsync("09121234567", "متن", Guid.Empty));
        Assert.Equal(0, apiIr.SendCount);
    }

    private static (SmsSenderRouter Router, SoapHandler Handler, StubApiIrClient ApiIr) Build(
        string parsGreenReply, SmsProvider? fallback)
    {
        var options = Options.Create(new SmsOptions
        {
            Provider = SmsProvider.ParsGreen,
            FallbackProvider = fallback,
            ParsGreen = new ParsGreenOptions { BaseUrl = "https://login.parsgreen.com/api/SendSMS.asmx", ApiKey = "KEY" },
        });
        var handler = new SoapHandler(parsGreenReply);
        var parsGreen = new ParsGreenSmsSender(
            new HttpClient(handler), TestDbContextFactory.Create(), options, NullLogger<ParsGreenSmsSender>.Instance);
        var stub = new StubApiIrClient();
        var router = new SmsSenderRouter(
            new ApiIrSmsSender(stub), parsGreen, options, NullLogger<SmsSenderRouter>.Instance);
        return (router, handler, stub);
    }

    private static string Envelope(string resultCode) =>
        $"""
        <?xml version="1.0" encoding="utf-8"?>
        <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
          <soap:Body>
            <SendResponse xmlns="http://ParsGreen.com/">
              <SendResult>{resultCode}</SendResult>
              <retStr>09121234567;0;1</retStr>
            </SendResponse>
          </soap:Body>
        </soap:Envelope>
        """;

    private sealed class SoapHandler(string body) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/xml"),
            });
        }
    }

    private sealed class StubApiIrClient : IApiIrClient
    {
        public int SendCount { get; private set; }

        public Task<bool> SendSmsAsync(string mobile, string text, Guid agencyId, CancellationToken ct = default)
        {
            SendCount++;
            return Task.FromResult(true);
        }

        public Task<bool> SmsOtpAsync(string mobile, string code, Guid agencyId, CancellationToken ct = default)
        {
            SendCount++;
            return Task.FromResult(true);
        }

        public Task<bool?> IsHolidayAsync(DateOnly date, Guid agencyId, CancellationToken ct = default) =>
            Task.FromResult<bool?>(null);

        public Task<string?> ChequeColorAsync(string sayadId, Guid agencyId, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<UnpaidChequeResult?> UnpaidChequeAsync(string nationalCode, Guid agencyId, CancellationToken ct = default) =>
            Task.FromResult<UnpaidChequeResult?>(null);

        public Task<ActiveLoansResult?> ActiveLoansAsync(string nationalCode, Guid agencyId, CancellationToken ct = default) =>
            Task.FromResult<ActiveLoansResult?>(null);
    }
}

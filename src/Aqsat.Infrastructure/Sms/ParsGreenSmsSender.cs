using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Aqsat.Application.Sms;
using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Aqsat.Infrastructure.Sms;

/// <summary>
/// ParsGreen SOAP panel sender, ported from the vendor sample in <c>SOAP/SOAP C#</c>.
///
/// The sample's generated proxy calls <c>https://login.parsgreen.com/api/SendSMS.asmx</c> with SOAP
/// action <c>http://ParsGreen.com/Send</c> and this signature:
/// <c>int Send(string signature, string toMobile, string smsBody, ref string retStr)</c>.
/// The return value is the vendor's own status code (1 = sent); <c>retStr</c> carries the
/// per-mobile trace ("mobile;status;recId"). Because the vendor's only supported SDK is a
/// .NET Framework DLL that cannot be referenced from net8.0, the same envelope is built and parsed
/// here over HttpClient — no System.Web.Services dependency, no binary vendor DLL.
///
/// Credentials follow the project's existing rule: the agency's own OrgSettings.SmsApiKey wins and
/// the platform-level configured key is the fallback, so an agency that has not pasted its own
/// signature still sends through the platform account.
/// </summary>
public sealed class ParsGreenSmsSender(
    HttpClient httpClient,
    AppDbContext dbContext,
    IOptions<SmsOptions> options,
    ILogger<ParsGreenSmsSender> logger) : ISmsSender
{
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace ParsGreen = "http://ParsGreen.com/";

    private const string SendAction = "http://ParsGreen.com/Send";
    private const int SuccessCode = 1;

    public async Task<bool> SendAsync(string mobile, string text, Guid agencyId, CancellationToken ct = default) =>
        await SendWithOutcomeAsync(mobile, text, agencyId, ct) == SmsSendOutcome.Sent;

    /// <summary>
    /// ParsGreen's SendOtp method generates its own code against a pre-approved pattern, which would
    /// hand a different code back than the one the caller generated and will later verify. The
    /// project's OTP services own code generation, so the code is delivered as an ordinary message
    /// instead — the same text-based fallback a panel without OTP support needs.
    /// </summary>
    public async Task<bool> SendOtpAsync(string mobile, string code, Guid agencyId, CancellationToken ct = default) =>
        await SendWithOutcomeAsync(mobile, code, agencyId, ct) == SmsSendOutcome.Sent;

    public async Task<SmsSendOutcome> SendWithOutcomeAsync(string mobile, string text, Guid agencyId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(mobile) || string.IsNullOrWhiteSpace(text))
        {
            return SmsSendOutcome.Failed;
        }

        var signature = await ResolveSignatureAsync(agencyId, ct);
        if (string.IsNullOrWhiteSpace(signature))
        {
            logger.LogWarning(
                "ParsGreen is the active SMS provider but neither OrgSettings.SmsApiKey for agency {AgencyId} nor Sms:ParsGreen:ApiKey is set — message not sent",
                agencyId);
            return SmsSendOutcome.Failed;
        }

        var envelope = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(Soap + "Envelope",
                new XAttribute(XNamespace.Xmlns + "xsi", "http://www.w3.org/2001/XMLSchema-instance"),
                new XAttribute(XNamespace.Xmlns + "xsd", "http://www.w3.org/2001/XMLSchema"),
                new XAttribute(XNamespace.Xmlns + "soap", Soap.NamespaceName),
                new XElement(Soap + "Body",
                    // retStr is an out parameter in the vendor proxy; the ASMX endpoint still
                    // expects the element in the request body, so it is sent empty.
                    new XElement(ParsGreen + "Send",
                        new XElement(ParsGreen + "signature", signature),
                        new XElement(ParsGreen + "toMobile", mobile),
                        new XElement(ParsGreen + "smsBody", text),
                        new XElement(ParsGreen + "retStr", string.Empty)))));

        // Same configured endpoint the typed client's BaseAddress uses, so pointing at a sandbox or
        // a different ParsGreen host is a single configuration change.
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(options.Value.ParsGreen.BaseUrl));
        request.Content = new StringContent(envelope.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml");
        request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{SendAction}\"");

        string body;
        try
        {
            using var response = await httpClient.SendAsync(request, ct);
            body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "ParsGreen answered HTTP {StatusCode} for {Mobile}: {Body}",
                    (int)response.StatusCode, Mask(mobile), Truncate(body));
                return SmsSendOutcome.Failed;
            }
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "ParsGreen request failed for {Mobile}", Mask(mobile));
            return ex is TaskCanceledException ? SmsSendOutcome.Ambiguous : SmsSendOutcome.Failed;
        }

        XDocument document;
        try
        {
            document = XDocument.Parse(body);
        }
        catch (XmlException ex)
        {
            logger.LogWarning(ex, "ParsGreen returned malformed SOAP XML for {Mobile}: {Body}", Mask(mobile), Truncate(body));
            return SmsSendOutcome.Ambiguous;
        }

        var fault = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "Fault");
        if (fault is not null)
        {
            var reason = fault.Descendants()
                .FirstOrDefault(e => e.Name.LocalName is "faultstring" or "Text" or "Reason")?.Value;
            logger.LogWarning("ParsGreen SOAP fault for {Mobile}: {Reason}", Mask(mobile), Truncate(reason));
            return SmsSendOutcome.Failed;
        }

        var resultText = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "SendResult")?.Value;
        if (!int.TryParse(resultText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
        {
            logger.LogWarning(
                "ParsGreen response carried no parsable SendResult for {Mobile}: {Body}", Mask(mobile), Truncate(body));
            return SmsSendOutcome.Ambiguous;
        }

        var retStr = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "retStr")?.Value;

        if (code == SuccessCode)
        {
            logger.LogInformation("ParsGreen accepted the SMS to {Mobile} ({RetStr})", Mask(mobile), Truncate(retStr));
            return SmsSendOutcome.Sent;
        }

        logger.LogWarning(
            "ParsGreen rejected the SMS to {Mobile}: code {Code} ({Reason}); retStr: {RetStr}",
            Mask(mobile), code, Describe(code), Truncate(retStr));
        return SmsSendOutcome.Failed;
    }

    /// <summary>The agency's own signature wins; the platform-level key is the fallback. A DB
    /// failure degrades to the platform key rather than dropping the message outright.</summary>
    private async Task<string?> ResolveSignatureAsync(Guid agencyId, CancellationToken ct)
    {
        var platformKey = options.Value.ParsGreen.ApiKey?.Trim();

        if (agencyId == Guid.Empty)
        {
            return platformKey;
        }

        string? agencyKey = null;
        try
        {
            agencyKey = await dbContext.OrgSettings.AsNoTracking()
                .Where(s => s.OrganizationId == agencyId)
                .Select(s => s.SmsApiKey)
                .FirstOrDefaultAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read OrgSettings.SmsApiKey for agency {AgencyId} — falling back to the platform ParsGreen key", agencyId);
        }

        return string.IsNullOrWhiteSpace(agencyKey) ? platformKey : agencyKey.Trim();
    }

    /// <summary>The vendor's status codes, from the help table on the sample's Send.aspx page.</summary>
    private static string Describe(int code) => code switch
    {
        -1 => "امضا معتبر نیست",
        0 => "ارسال نشد",
        2 => "پیامک معتبر نیست",
        3 => "هیچ شماره موبایلی موجود نیست",
        4 => "متن فیلتر شده است",
        5 => "اپراتور قطع است",
        6 => "ارسال مجاز نیست",
        7 => "حساب کاربری فعال نیست",
        8 => "اعتبار کافی نیست",
        9 => "محدودیت تعداد درخواست",
        10 => "محدودیت ارسال روزانه",
        11 => "شماره پیامک معتبر نیست",
        _ => "کد وضعیت ناشناخته",
    };

    private static string Mask(string mobile) =>
        mobile.Length <= 4 ? mobile : $"••••{mobile[^4..]}";

    private static string Truncate(string? value) =>
        string.IsNullOrEmpty(value) ? "—" : value.Length <= 300 ? value : value[..300];
}

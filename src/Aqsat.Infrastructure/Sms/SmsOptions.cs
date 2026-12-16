using Aqsat.Application.Sms;

namespace Aqsat.Infrastructure.Sms;

public sealed class SmsOptions
{
    public const string SectionName = "Sms";

    /// <summary>Defaults to api.ir so an installation that already sends SMS keeps working after
    /// this switch is deployed. ParsGreen only takes over when explicitly configured.</summary>
    public SmsProvider Provider { get; set; } = SmsProvider.ApiIr;

    /// <summary>Second panel tried only when the primary definitely did not deliver. Null (the
    /// default) or equal to Provider = no failover.</summary>
    public SmsProvider? FallbackProvider { get; set; }

    public ParsGreenOptions ParsGreen { get; set; } = new();
}

public sealed class ParsGreenOptions
{
    /// <summary>The ASMX endpoint from the vendor's own sample proxy
    /// (SOAP/SOAP C#/packages/PARSGREEN.9.1.5/lib/net40/PARSGREEN.dll).</summary>
    public string BaseUrl { get; set; } = "https://login.parsgreen.com/api/SendSMS.asmx";

    /// <summary>Platform-level fallback signature (the panel's «امضای دیجیتال», a GUID). An
    /// agency's own OrgSettings.SmsApiKey wins when present, exactly like the api.ir key.</summary>
    public string ApiKey { get; set; } = string.Empty;

    public int TimeoutSeconds { get; set; } = 30;
}

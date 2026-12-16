namespace Aqsat.Application.Sms;

/// <summary>
/// Which upstream SMS panel actually delivers a message. Selected once for the whole installation
/// (configuration: <c>Sms:Provider</c>) because the two panels have different credential formats;
/// per-agency credentials themselves still live in OrgSettings.SmsApiKey.
/// </summary>
public enum SmsProvider
{
    /// <summary>api.ir — the original sender (ISmsSender was first implemented on it).</summary>
    ApiIr = 0,

    /// <summary>ParsGreen — SOAP panel at login.parsgreen.com (see the SOAP/ sample folder).</summary>
    ParsGreen = 1,
}

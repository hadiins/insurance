using Aqsat.Domain.Common;

namespace Aqsat.Domain;

/// <summary>
/// Singleton row (at most one) holding the platform-wide بله (Bale) configuration — platform-level
/// exactly like ApiIrSettings/PlatformPaymentSettings: no AgencyId, not RLS-scoped, Platform.Owner-
/// only panel. One API deployment serves every agency's بله bot (only the webhook TOKEN differs per
/// agency — see OrgSettings.BaleWebhookToken), so the public base URL is set once here instead of in
/// appsettings.*.json; moving to a new VPS/host means editing this panel, not redeploying a config
/// file. AgencySettingsController falls back to configuration ("Bale:ApiPublicBaseUrl") for any
/// install that has not set this row yet.
/// </summary>
public class PlatformBaleSettings : SoftDeletableEntity
{
    /// <summary>This API's own externally reachable HTTPS origin (not the frontend) — بله's
    /// setWebhook is called with {ApiPublicBaseUrl}/api/bale/webhook/{token}. Null/empty = fall
    /// back to configuration ("Bale:ApiPublicBaseUrl").</summary>
    public string? ApiPublicBaseUrl { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedByUserId { get; set; }
}

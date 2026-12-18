namespace Aqsat.Application.Bale;

/// <summary>
/// The single بله client every consumer injects — mirrors ISmsSender's shape so Bale follows the
/// same DI pattern as the SMS panels. Each agency's own bot token lives in OrgSettings.BaleBotToken
/// (owner decision 2026-12-17: per-agency bot, resolved per call, never a platform-level fallback —
/// unlike SmsApiKey, a bot and its webhook belong to exactly one agency).
/// </summary>
public interface IBaleClient
{
    /// <summary>Plain text message to an already-linked chat.</summary>
    Task<bool> SendTextAsync(Guid agencyId, long chatId, string text, CancellationToken ct = default);

    /// <summary>The one-button "share my contact" prompt that starts the linking flow — Bale
    /// returns the real Contact.phone_number from its own server when the user taps it, which is
    /// what makes this flow spoof-proof without an OTP layer (owner decision).</summary>
    Task<bool> SendContactRequestAsync(Guid agencyId, long chatId, string promptText, CancellationToken ct = default);

    /// <summary>Points this agency's bot at our webhook URL. Called when the agency saves its bot
    /// token in settings, and again whenever the webhook token is rotated.</summary>
    Task<bool> SetWebhookAsync(Guid agencyId, string webhookUrl, CancellationToken ct = default);
}

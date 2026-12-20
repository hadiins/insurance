using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aqsat.Application.Bale;
using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Aqsat.Infrastructure.Bale;

/// <summary>HTTP client for بله's bot API (tapi.bale.ai/bot&lt;TOKEN&gt;/METHOD). Unlike
/// ParsGreenSmsSender/ApiIrClient there is NO platform-level fallback token here — a bot belongs to
/// exactly one agency, so a missing/disabled OrgSettings.BaleBotToken simply means this agency
/// hasn't turned Bale on yet (reported back as false, never silently retried against someone
/// else's bot).</summary>
public sealed class BaleClient(
    HttpClient http,
    AppDbContext dbContext,
    ILogger<BaleClient> logger) : IBaleClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public Task<bool> SendTextAsync(Guid agencyId, long chatId, string text, CancellationToken ct = default) =>
        CallAsync(agencyId, "sendMessage", new SendMessageRequest(chatId, text), ct);

    public Task<bool> SendContactRequestAsync(Guid agencyId, long chatId, string promptText, CancellationToken ct = default) =>
        CallAsync(agencyId, "sendMessage", new SendMessageRequest(
            chatId, promptText,
            ReplyMarkup: new ReplyKeyboardMarkup(
                [[new KeyboardButton("ارسال شمارهٔ تماس من", RequestContact: true)]],
                ResizeKeyboard: true, OneTimeKeyboard: true)),
            ct);

    public async Task<BaleWebhookResult> SetWebhookAsync(Guid agencyId, string webhookUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(webhookUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            logger.LogWarning("بله setWebhook برای نمایندگی {AgencyId} رد شد: آدرس وبهوک باید https باشد.", agencyId);
            return BaleWebhookResult.Rejected;
        }

        var token = await ResolveTokenAsync(agencyId, ct);
        if (token is null)
        {
            return BaleWebhookResult.Rejected;
        }

        try
        {
            using var response = await http.PostAsJsonAsync(BuildMethodUri(token, "setWebhook"), new { url = webhookUrl }, JsonOptions, ct);
            return await ReadOkAsync(response, agencyId, "setWebhook", token, ct)
                ? BaleWebhookResult.Ok
                : BaleWebhookResult.Rejected;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("بله setWebhook برای نمایندگی {AgencyId} ناموفق بود (خطای اتصال): {ErrorType} {Message}",
                agencyId, ex.GetType().Name, Sanitize(ex.Message, token));
            return BaleWebhookResult.NetworkFailure;
        }
    }

    private async Task<bool> CallAsync<TRequest>(Guid agencyId, string method, TRequest request, CancellationToken ct)
    {
        var token = await ResolveTokenAsync(agencyId, ct);
        if (token is null)
        {
            logger.LogWarning("بله غیرفعال است یا توکن ندارد برای نمایندگی {AgencyId}؛ ارسال انجام نشد.", agencyId);
            return false;
        }

        try
        {
            using var response = await http.PostAsJsonAsync(BuildMethodUri(token, method), request, JsonOptions, ct);
            return await ReadOkAsync(response, agencyId, method, token, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("بله {Method} برای نمایندگی {AgencyId} ناموفق بود: {ErrorType} {Message}",
                method, agencyId, ex.GetType().Name, Sanitize(ex.Message, token));
            return false;
        }
    }

    /// <summary>Bale bot tokens contain a colon (e.g. 59522770:ABC...), so a relative URI
    /// starting with "bot{token}" is parsed with the token prefix as its scheme and HttpClient
    /// throws NotSupportedException. Build the absolute URI from BaseAddress instead.</summary>
    private Uri BuildMethodUri(string token, string method)
    {
        var baseAddress = http.BaseAddress
            ?? throw new InvalidOperationException("Bale:BaseUrl is not configured.");
        return new Uri($"{baseAddress.AbsoluteUri.TrimEnd('/')}/bot{token}/{method}");
    }

    /// <summary>Reads Bale's ok/error_code/description envelope and logs a failed response with
    /// the description Bale returned (e.g. "url: must use https protocol"). The bot token is
    /// scrubbed from anything logged — the request URL itself is never logged because the typed
    /// HttpClient is registered with RemoveAllLoggers().</summary>
    private async Task<bool> ReadOkAsync(
        HttpResponseMessage response, Guid agencyId, string method, string token, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        BaleApiResponse? parsed = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                parsed = JsonSerializer.Deserialize<BaleApiResponse>(body, JsonOptions);
            }
            catch (JsonException)
            {
                // Non-JSON error pages still fall through to the warning below.
            }
        }

        if (response.IsSuccessStatusCode && parsed?.Ok == true)
        {
            return true;
        }

        var description = !string.IsNullOrWhiteSpace(parsed?.Description)
            ? parsed!.Description!
            : body;
        logger.LogWarning(
            "بله {Method} برای نمایندگی {AgencyId} ناموفق بود: HTTP {StatusCode}، کد خطا {ErrorCode}، توضیح: {Description}",
            method, agencyId, (int)response.StatusCode, parsed?.ErrorCode, Sanitize(description, token));
        return false;
    }

    private static string Sanitize(string? text, string token)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "(پاسخ خالی)";
        }

        var sanitized = string.IsNullOrEmpty(token) ? text : text.Replace(token, "***");
        return sanitized.Length > 500 ? sanitized[..500] + "…" : sanitized;
    }

    /// <summary>Per-agency only — no platform-level fallback (a bot belongs to exactly one agency).</summary>
    private async Task<string?> ResolveTokenAsync(Guid agencyId, CancellationToken ct)
    {
        if (agencyId == Guid.Empty)
        {
            return null;
        }

        try
        {
            var settings = await dbContext.OrgSettings.AsNoTracking()
                .Where(s => s.OrganizationId == agencyId)
                .Select(s => new { s.BaleEnabled, s.BaleModuleEnabled, s.BaleBotToken })
                .FirstOrDefaultAsync(ct);
            // BaleModuleEnabled is the owner-controlled module gate (owner decision 2026-12-18) —
            // checked here too, in defense in depth, so a stale BaleEnabled=true can never reach
            // بله after the owner turns the module off for this agency.
            return settings is { BaleEnabled: true, BaleModuleEnabled: true } && !string.IsNullOrWhiteSpace(settings.BaleBotToken)
                ? settings.BaleBotToken.Trim()
                : null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read OrgSettings.BaleBotToken for agency {AgencyId}", agencyId);
            return null;
        }
    }

    private sealed record SendMessageRequest(long ChatId, string Text, ReplyKeyboardMarkup? ReplyMarkup = null);
    private sealed record ReplyKeyboardMarkup(KeyboardButton[][] Keyboard, bool ResizeKeyboard, bool OneTimeKeyboard);
    private sealed record KeyboardButton(string Text, bool? RequestContact = null);
    private sealed record BaleApiResponse(bool Ok, int? ErrorCode = null, string? Description = null);
}

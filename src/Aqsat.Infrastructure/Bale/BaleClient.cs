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

    public async Task<bool> SetWebhookAsync(Guid agencyId, string webhookUrl, CancellationToken ct = default)
    {
        var token = await ResolveTokenAsync(agencyId, ct);
        if (token is null)
        {
            return false;
        }

        try
        {
            using var response = await http.PostAsJsonAsync($"bot{token}/setWebhook", new { url = webhookUrl }, JsonOptions, ct);
            return await ReadOkAsync(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "بله setWebhook failed for agency {AgencyId}", agencyId);
            return false;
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
            using var response = await http.PostAsJsonAsync($"bot{token}/{method}", request, JsonOptions, ct);
            return await ReadOkAsync(response, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning(ex, "بله {Method} failed for agency {AgencyId}", method, agencyId);
            return false;
        }
    }

    private static async Task<bool> ReadOkAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            return false;
        }

        var body = await response.Content.ReadFromJsonAsync<BaleApiResponse>(JsonOptions, ct);
        return body?.Ok == true;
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
    private sealed record BaleApiResponse(bool Ok);
}

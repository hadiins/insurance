using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// The platform-wide بله (Bale) half of the owner panel — same audience as ApiIrSettingsController
/// and the payment half of PlatformPaymentController (Platform.Owner only). GET/PUT only, no
/// delete: the singleton row is created on first read and never removed, so the client always has
/// a settings source (worst case it falls back to configuration). Saving here takes effect the next
/// time any agency enables/re-enables بله — AgencySettingsController resolves this row first,
/// falling back to Bale:ApiPublicBaseUrl in configuration — no container recreate and no
/// appsettings.Production.json edit needed when the VPS/host changes.
/// </summary>
[ApiController]
[Route("api/platform/bale")]
[Authorize(Policy = Permissions.PlatformOwner)]
public sealed class PlatformBaleSettingsController(
    AppDbContext dbContext, ICurrentUserContext currentUser, SecurityEventWriter securityEvents) : ControllerBase
{
    [HttpGet("settings")]
    public async Task<ActionResult<PlatformBaleSettingsDto>> GetSettings(CancellationToken ct)
    {
        var settings = await GetOrCreateAsync(ct);
        return Ok(new PlatformBaleSettingsDto(
            settings.ApiPublicBaseUrl,
            settings.UpdatedAt == default ? null : settings.UpdatedAt));
    }

    [HttpPut("settings")]
    public async Task<ActionResult<PlatformBaleSettingsDto>> UpdateSettings(UpdatePlatformBaleSettingsRequest request, CancellationToken ct)
    {
        var rawBaseUrl = request.ApiPublicBaseUrl?.Trim();
        if (!string.IsNullOrWhiteSpace(rawBaseUrl) && !IsHttpsPublicBaseUrl(rawBaseUrl))
        {
            return ValidationProblem("آدرس عمومی سرور برای وبهوک بله باید یک آدرس کامل با https باشد (مثال: https://ins2.runasp.net).");
        }

        var settings = await GetOrCreateAsync(ct);
        settings.ApiPublicBaseUrl = string.IsNullOrWhiteSpace(rawBaseUrl)
            ? null
            : rawBaseUrl.TrimEnd('/');
        settings.UpdatedAt = DateTimeOffset.UtcNow;
        settings.UpdatedByUserId = currentUser.UserId;
        await dbContext.SaveChangesAsync(ct);

        // Platform-wide setting — no AgencyId to hang an AuditEntry row on, so the security feed is
        // the only trail (same rule as ApiIrSettingsController).
        await securityEvents.WriteAsync(
            SecurityEventType.SensitiveSettingChanged, SecuritySeverity.Warning,
            "آدرس عمومی سرور برای وبهوک بله تغییر کرد.",
            cancellationToken: ct);

        return Ok(new PlatformBaleSettingsDto(settings.ApiPublicBaseUrl, settings.UpdatedAt));
    }

    /// <summary>Bale's setWebhook rejects any URL that is not HTTPS. Requiring it here prevents a
    /// saved http:// base URL from failing only later, when an agency tries to enable its bot.</summary>
    private static bool IsHttpsPublicBaseUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && !string.IsNullOrWhiteSpace(uri.Host);

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });

    private async Task<PlatformBaleSettings> GetOrCreateAsync(CancellationToken ct)
    {
        // Deliberately tracked (no AsNoTracking) — same reasoning as ApiIrSettingsController:
        // UpdateSettings mutates the returned row and relies on the change tracker to persist it.
        var settings = await dbContext.PlatformBaleSettings.SingleOrDefaultAsync(ct);
        if (settings is not null)
        {
            return settings;
        }

        settings = new PlatformBaleSettings();
        dbContext.PlatformBaleSettings.Add(settings);
        await dbContext.SaveChangesAsync(ct);
        return settings;
    }
}

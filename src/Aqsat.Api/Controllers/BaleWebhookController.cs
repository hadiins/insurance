using System.Text.Json;
using Aqsat.Infrastructure.Bale;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>بله's webhook endpoint — anonymous like PortalPublicController, the opaque per-agency
/// token in the URL is the credential (resolved via the RLS-exempt BaleWebhookTokenIndex). Always
/// returns 200, even for an unrecognized token or an unhandled update shape, so Bale never
/// retry-storms this endpoint on something it will never accept differently next time; real
/// failures are logged, not surfaced to the caller (rule 15 — logged, never swallowed silently).</summary>
[ApiController]
[Route("api/bale/webhook")]
[AllowAnonymous]
[EnableRateLimiting("bale")]
public sealed class BaleWebhookController(
    AppDbContext dbContext, BaleWebhookService service, ILogger<BaleWebhookController> logger) : ControllerBase
{
    [HttpPost("{token}")]
    public async Task<IActionResult> Receive(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length is < 20 or > 43)
        {
            return Ok();
        }

        var agencyId = await dbContext.BaleWebhookTokenIndex.AsNoTracking()
            .Where(t => t.Token == token)
            .Select(t => t.AgencyId)
            .FirstOrDefaultAsync(ct);
        if (agencyId == Guid.Empty)
        {
            return Ok();
        }

        JsonElement update;
        try
        {
            using var document = await JsonDocument.ParseAsync(Request.Body, cancellationToken: ct);
            update = document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "بله webhook: invalid JSON body for agency {AgencyId}", agencyId);
            return Ok();
        }

        try
        {
            await service.HandleUpdateAsync(agencyId, update, HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "بله webhook processing failed for agency {AgencyId}", agencyId);
        }

        return Ok();
    }
}

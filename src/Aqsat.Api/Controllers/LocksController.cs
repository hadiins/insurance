using Aqsat.Api.Contracts;
using Aqsat.Api.Hubs;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Application.Concurrency;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// docs/TASKS.md Task 11, Layer 3 (docs/CONCURRENCY.md §4). Acquire/release/status need only reference-data
/// read (staff, not a marketer-panel login); beyond that acquiring is not a permission-gated
/// action by itself — the underlying write endpoint the lock protects already enforces its own
/// permission; a lock is a coordination courtesy, not the authorization boundary. Force-release is
/// the one path that IS gated, on Lock.ForceRelease, with its three non-negotiable requirements: a
/// reason of at least 10 characters, an immutable audit row, and instant notification to the
/// previous holder.
/// </summary>
[ApiController]
[Route("api/locks")]
[Authorize]
public sealed class LocksController(
    AppDbContext dbContext,
    ILockService lockService,
    ICurrentUserContext currentUser,
    IHubContext<PresenceHub> presenceHub,
    ILogger<LocksController> logger) : ControllerBase
{
    /// <summary>The only entity kinds a lock may be taken on — the same set ForceRelease maps to a
    /// PolicyId, and the set the concurrency UI actually locks. EntityType is client-supplied, so
    /// without this an arbitrary string was persisted as a lock row that a later force-release could
    /// not resolve.</summary>
    private static readonly string[] SupportedEntityTypes = [nameof(Policy), nameof(Installment), nameof(Collateral)];

    [HttpPost("acquire")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<LockStatusDto>> Acquire(AcquireLockRequest request, CancellationToken ct)
    {
        if (request.DurationMinutes <= 0)
        {
            return ValidationProblem("مدت قفل باید مثبت باشد.");
        }

        if (!TryNormalizeEntityType(request.EntityType, out var entityType))
        {
            return ValidationProblem($"نوع موجودیت «{request.EntityType}» برای قفل پشتیبانی نمی‌شود.");
        }

        var status = await lockService.AcquireOrRenewAsync(
            currentUser.ActiveOrganizationId, entityType, request.EntityId,
            currentUser.UserId, currentUser.DisplayName, TimeSpan.FromMinutes(request.DurationMinutes), ct);

        return Ok(ToDto(status));
    }

    [HttpPost("release")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<IActionResult> Release(ReleaseLockRequest request, CancellationToken ct)
    {
        if (!TryNormalizeEntityType(request.EntityType, out var entityType))
        {
            return ValidationProblem($"نوع موجودیت «{request.EntityType}» برای قفل پشتیبانی نمی‌شود.");
        }

        await lockService.ReleaseAsync(entityType, request.EntityId, currentUser.UserId, ct);
        return NoContent();
    }

    [HttpGet("status")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<LockStatusDto?>> Status([FromQuery] string entityType, [FromQuery] Guid entityId, CancellationToken ct)
    {
        if (!TryNormalizeEntityType(entityType, out var normalized))
        {
            return ValidationProblem($"نوع موجودیت «{entityType}» برای قفل پشتیبانی نمی‌شود.");
        }

        var status = await lockService.GetActiveAsync(normalized, entityId, ct);
        return Ok(status is null ? null : ToDto(status.Value));
    }

    [HttpPost("{id:guid}/force-release")]
    [Authorize(Policy = Permissions.LockForceRelease)]
    public async Task<IActionResult> ForceRelease(Guid id, ForceReleaseLockRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length < 10)
        {
            return ValidationProblem("دلیل آزادسازی الزامی است (حداقل ۱۰ کاراکتر).");
        }

        var result = await lockService.ForceReleaseAsync(id, currentUser.UserId, request.Reason.Trim(), ct);
        if (result is null)
        {
            return NotFound();
        }

        var policyId = await ResolvePolicyIdAsync(result.Value.EntityType, result.Value.EntityId, ct);

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = result.Value.AgencyId,
            UserId = currentUser.UserId,
            UserDisplayName = currentUser.DisplayName,
            EntityType = result.Value.EntityType,
            EntityId = result.Value.EntityId,
            PolicyId = policyId,
            Action = AuditAction.LockForceReleased,
            Description = $"قفل {result.Value.PreviousHolderDisplayName} توسط {currentUser.DisplayName} آزاد شد. دلیل: {request.Reason.Trim()}",
            OccurredAt = DateTimeOffset.UtcNow,
            IpAddress = CurrentRequestContext.IpAddress,
        });
        await dbContext.SaveChangesAsync(ct);

        await presenceHub.Clients.User(result.Value.PreviousHolderUserId.ToString()).SendAsync(
            "LockRevoked",
            new
            {
                entityType = result.Value.EntityType,
                entityId = result.Value.EntityId,
                reason = request.Reason.Trim(),
                by = currentUser.DisplayName,
            },
            ct);

        return NoContent();
    }

    /// <summary>Maps a lock's subject to the PolicyId every audit row must carry (CLAUDE.md rule 28).
    /// An entity type outside the supported set can still exist in the table (rows written before
    /// Acquire started validating) — releasing such a lock must not throw, or the audit row and the
    /// holder notification below would be skipped after the release already committed. Guid.Empty is
    /// the same File-less sentinel the agency-wide audit rows use.</summary>
    private async Task<Guid> ResolvePolicyIdAsync(string entityType, Guid entityId, CancellationToken ct)
    {
        switch (entityType)
        {
            case nameof(Policy):
                return entityId;
            case nameof(Installment):
                return await dbContext.Installments.AsNoTracking()
                    .Where(i => i.Id == entityId).Select(i => i.PolicyId).FirstOrDefaultAsync(ct);
            case nameof(Collateral):
                return await dbContext.Collaterals.AsNoTracking()
                    .Where(c => c.Id == entityId).Select(c => c.PolicyId).FirstOrDefaultAsync(ct);
            default:
                logger.LogWarning(
                    "Force-released a lock whose entity type {EntityType} is not supported; the audit row carries PolicyId = Guid.Empty.",
                    entityType);
                return Guid.Empty;
        }
    }

    private static bool TryNormalizeEntityType(string? entityType, out string normalized)
    {
        var match = SupportedEntityTypes.FirstOrDefault(
            type => string.Equals(type, entityType?.Trim(), StringComparison.OrdinalIgnoreCase));
        normalized = match ?? string.Empty;
        return match is not null;
    }

    private static LockStatusDto ToDto(LockStatus status) =>
        new(status.AcquiredByMe, status.LockId, status.LockedByUserId, status.LockedByDisplayName, status.AcquiredAt, status.ExpiresAt);

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });
}

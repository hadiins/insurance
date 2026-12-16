using Aqsat.Api.Contracts;
using Aqsat.Application.ApiIr;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// docs/TASKS.md Task 18 — cheque / promissory-note tracking (agent-requested). Registration,
/// status lifecycle (Held → AtBank → Cleared/Bounced), an upcoming view, and the ChequeColor lookup
/// (cached 30 days — CLAUDE.md rule 26, already implemented in ApiIrClient since Task 14).
/// </summary>
[ApiController]
[Route("api/collateral")]
[Authorize(Policy = Permissions.PolicyRead)]
public sealed class CollateralController(AppDbContext dbContext, IApiIrClient apiIrClient, ICurrentUserContext currentUser) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<CollateralDto>>> List(
        [FromQuery] string? type, [FromQuery] string? status, [FromQuery] int? upcomingDays, CancellationToken ct)
    {
        var query = dbContext.Collaterals.AsNoTracking().Include(c => c.Policy).ThenInclude(p => p.Customer).AsQueryable();

        if (!string.IsNullOrWhiteSpace(type) && Enum.TryParse<CollateralType>(type, ignoreCase: true, out var parsedType))
        {
            query = query.Where(c => c.Type == parsedType);
        }

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<CollateralStatus>(status, ignoreCase: true, out var parsedStatus))
        {
            query = query.Where(c => c.Status == parsedStatus);
        }

        if (upcomingDays is { } days)
        {
            var today = IranClock.Today();
            var horizon = today.AddDays(days);
            query = query.Where(c => c.DueDate != null && c.DueDate >= today && c.DueDate <= horizon
                && c.Status != CollateralStatus.Cleared && c.Status != CollateralStatus.Bounced
                && c.Status != CollateralStatus.Returned);
        }

        var items = await query
            .OrderBy(c => c.DueDate)
            .Select(c => ToDto(c))
            .ToListAsync(ct);

        return Ok(items);
    }

    [HttpPost]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<CollateralDto>> Create(CreateCollateralRequest request, CancellationToken ct)
    {
        if (!Enum.TryParse<CollateralType>(request.Type, ignoreCase: true, out var type))
        {
            return ValidationProblem("نوع وثیقه نامعتبر است.");
        }

        if (request.Amount <= 0)
        {
            return ValidationProblem("مبلغ باید مثبت باشد.");
        }

        // Resolve PolicyId — accepts a GUID or a policy number (Unique per agency).
        // This handles the common case where the user types the human-readable policy number
        // instead of the internal GUID.
        Guid resolvedPolicyId;
        if (Guid.TryParse(request.PolicyId, out var guid))
        {
            resolvedPolicyId = guid;
        }
        else
        {
            var byNumber = await dbContext.Policies.AsNoTracking()
                .Where(p => p.PolicyNumber == request.PolicyId && p.AgencyId == currentUser.ActiveOrganizationId)
                .Select(p => p.Id)
                .FirstOrDefaultAsync(ct);
            if (byNumber == Guid.Empty)
            {
                return ValidationProblem("بیمه‌نامه با این شماره یافت نشد.");
            }
            resolvedPolicyId = byNumber;
        }

        var policyStatus = await dbContext.Policies.AsNoTracking()
            .Where(p => p.Id == resolvedPolicyId)
            .Select(p => (PolicyStatus?)p.Status)
            .FirstOrDefaultAsync(ct);
        if (policyStatus is null)
        {
            return ValidationProblem("بیمه‌نامه یافت نشد.");
        }

        if (policyStatus == PolicyStatus.Cancelled)
        {
            return ValidationProblem("ثبت وثیقه برای بیمه‌نامهٔ باطل‌شده مجاز نیست.");
        }

        if (type == CollateralType.ChequeSayadi && string.IsNullOrWhiteSpace(request.SayadId))
        {
            return ValidationProblem("شناسهٔ صیادی چک الزامی است.");
        }

        var collateral = new Collateral
        {
            AgencyId = currentUser.ActiveOrganizationId,
            PolicyId = resolvedPolicyId,
            Type = type,
            SayadId = request.SayadId?.Trim(),
            ChequeSerial = request.ChequeSerial?.Trim(),
            BankName = request.BankName?.Trim(),
            Amount = request.Amount,
            DueDate = request.DueDate,
            Status = CollateralStatus.Held,
        };
        dbContext.Collaterals.Add(collateral);
        await dbContext.SaveChangesAsync(ct);

        var saved = await dbContext.Collaterals.AsNoTracking()
            .Include(c => c.Policy).ThenInclude(p => p.Customer)
            .FirstAsync(c => c.Id == collateral.Id, ct);
        return Ok(ToDto(saved));
    }

    [HttpPut("{id:guid}/status")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<CollateralDto>> UpdateStatus(Guid id, UpdateCollateralStatusRequest request, CancellationToken ct)
    {
        if (!Enum.TryParse<CollateralStatus>(request.Status, ignoreCase: true, out var status))
        {
            return ValidationProblem("وضعیت نامعتبر است.");
        }

        var collateral = await dbContext.Collaterals.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (collateral is null)
        {
            return NotFound();
        }

        // Cleared, Bounced and Returned are terminal — a cashed, bank-refused, or handed-back
        // guarantee cheque is a historical fact; "un-cashing" one would falsify the collateral
        // history (the same terminal rule the payment-cheque view enforces). Held ↔ AtBank stays
        // free: a deposit can legitimately be postponed, and a branch may record Held →
        // Cleared/Bounced without the bank stage.
        if (collateral.Status is CollateralStatus.Cleared or CollateralStatus.Bounced or CollateralStatus.Returned)
        {
            return ValidationProblem("چک تسویه‌شده، برگشتی یا عودت‌شده پایانی است و وضعیت آن قابل تغییر نیست.");
        }

        collateral.Status = status;
        await dbContext.SaveChangesAsync(ct);

        var saved = await dbContext.Collaterals.AsNoTracking()
            .Include(c => c.Policy).ThenInclude(p => p.Customer)
            .FirstAsync(c => c.Id == collateral.Id, ct);
        return Ok(ToDto(saved));
    }

    /// <summary>docs/PHASE-1-SPEC.md §6 — a real, costed api.ir call (150 toman) behind a manual
    /// button, never automatic — the agent decides when the color check is worth paying for.</summary>
    [HttpPost("{id:guid}/check-color")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<CollateralDto>> CheckColor(Guid id, CancellationToken ct)
    {
        var collateral = await dbContext.Collaterals.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (collateral is null)
        {
            return NotFound();
        }

        if (collateral.Type != CollateralType.ChequeSayadi || string.IsNullOrWhiteSpace(collateral.SayadId))
        {
            return ValidationProblem("استعلام رنگ چک فقط برای چک صیادی با شناسهٔ معتبر ممکن است.");
        }

        // A paid api.ir call (150 toman) — a network failure must come back as a Persian reason,
        // not a raw 500 (rule 15); the agent decides whether to retry and pay again.
        string? color;
        try
        {
            color = await apiIrClient.ChequeColorAsync(collateral.SayadId, collateral.AgencyId, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        {
            return Problem(
                title: "استعلام رنگ چک از سرویس api.ir در دسترس نیست؛ لطفاً بعداً دوباره تلاش کنید.",
                statusCode: StatusCodes.Status502BadGateway);
        }

        if (color is null)
        {
            return ValidationProblem("سرویس api.ir برای این شناسهٔ صیادی پاسخی برنگرداند؛ اعتبار حساب api.ir را بررسی کنید.");
        }

        collateral.ColorCode = color;
        collateral.CheckedAt = DateTimeOffset.UtcNow;
        await dbContext.SaveChangesAsync(ct);

        var saved = await dbContext.Collaterals.AsNoTracking()
            .Include(c => c.Policy).ThenInclude(p => p.Customer)
            .FirstAsync(c => c.Id == collateral.Id, ct);
        return Ok(ToDto(saved));
    }

    private static CollateralDto ToDto(Collateral c) => new(
        c.Id, c.PolicyId, c.Policy.PolicyNumber, c.Policy.Customer.FullName, c.Type.ToString(),
        c.SayadId, c.ChequeSerial, c.BankName, c.Amount, c.DueDate, c.Status.ToString(), c.ColorCode, c.CheckedAt);

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });
}

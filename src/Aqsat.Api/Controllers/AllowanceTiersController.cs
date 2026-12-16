using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// «ذخیرهٔ پله‌ای مطالبات مشکوک‌الوصول» — the agency's allowance ladder, versioned by
/// EffectiveFrom exactly like <see cref="VatRate"/>. A rung says: from N days past the
/// installment's SettlementDeadline, provision a cumulative P% of the balance still outstanding
/// then (the P&amp;L gets the differences, so the same portion is never booked twice).
///
/// Kept in a table, not a constant: every agency's recovery experience differs, and the ladder is
/// a policy decision — a hardcoded ladder would silently mis-provision every agency. No rows
/// configured → the classic single 100% step at OrgSettings.DefaultWriteOffDays, so nothing changes
/// until the agency configures one.
/// </summary>
[ApiController]
[Route("api/settings/allowance-tiers")]
public sealed class AllowanceTiersController(AppDbContext dbContext, ICurrentUserContext currentUser) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.PolicyReadOrSettingsWrite)]
    public async Task<ActionResult<IReadOnlyList<AllowanceTierDto>>> List(CancellationToken ct)
    {
        var tiers = await dbContext.AllowanceTiers
            .AsNoTracking()
            .OrderByDescending(t => t.EffectiveFrom)
            .ThenBy(t => t.MinDaysOverdue)
            .Select(t => new AllowanceTierDto(t.Id, t.MinDaysOverdue, t.Percent, t.EffectiveFrom))
            .ToListAsync(ct);

        return Ok(tiers);
    }

    [HttpPut]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<IReadOnlyList<AllowanceTierDto>>> SetLadder(
        SetAllowanceLadderRequest request, CancellationToken ct)
    {
        if (request.Tiers.Count == 0)
        {
            return ValidationProblem("حداقل یک پله لازم است.");
        }

        var previousDays = -1;
        var previousPercent = 0m;
        var sorted = request.Tiers.OrderBy(t => t.MinDaysOverdue).ToList();
        foreach (var tier in sorted)
        {
            if (tier.MinDaysOverdue < 0)
            {
                return ValidationProblem("تعداد روز تأخیر نمی‌تواند منفی باشد.");
            }

            // Two rungs at the same age are a typo with two amounts; and a rung that does not add
            // percent would provision less the longer the debt sits — a credit, not an allowance.
            if (tier.MinDaysOverdue <= previousDays)
            {
                return ValidationProblem("تعداد روز هر پله باید از پلهٔ قبلی بیشتر باشد.");
            }

            if (tier.Percent <= previousPercent || tier.Percent > 100)
            {
                return ValidationProblem("درصد ذخیره باید صعودی باشد و از ۱۰۰ بیشتر نشود (درصد تجمعی).");
            }

            previousDays = tier.MinDaysOverdue;
            previousPercent = tier.Percent;
        }

        // A ladder that stops at 50% never fully expenses a defaulted debt; the recovery window
        // rule this replaces meant "the whole balance is expensed", so the last rung must be 100%.
        if (previousPercent != 100)
        {
            return ValidationProblem("پلهٔ آخر باید ۱۰۰٪ باشد تا کل ماندهٔ قسط نکول‌شده ذخیره شود.");
        }

        // The ladder is dated, never edited: a second set for the same day would make the
        // version chosen for one installment ambiguous.
        if (await dbContext.AllowanceTiers.AnyAsync(t => t.EffectiveFrom == request.EffectiveFrom, ct))
        {
            return ValidationProblem("برای این تاریخ قبلاً پله ثبت شده است؛ تاریخ جدیدتری بدهید.");
        }

        var rows = sorted
            .Select(t => new AllowanceTier
            {
                AgencyId = currentUser.ActiveOrganizationId,
                MinDaysOverdue = t.MinDaysOverdue,
                Percent = t.Percent,
                EffectiveFrom = request.EffectiveFrom,
            })
            .ToList();
        dbContext.AllowanceTiers.AddRange(rows);
        await dbContext.SaveChangesAsync(ct);

        return Ok(rows
            .Select(t => new AllowanceTierDto(t.Id, t.MinDaysOverdue, t.Percent, t.EffectiveFrom))
            .ToList());
    }

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });
}

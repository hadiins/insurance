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
/// «مالیات بر ارزش افزوده» — the VAT rate on the agency's own service fee, versioned by
/// EffectiveFrom exactly like «کارمزد از بیمه‌گر» (AgencyCommissionRatesController). The rate is
/// whatever the law says at the time (9% before 1400, 10% since, and the budget law can change it),
/// so it lives in a dated table instead of a constant; Policy.VatAmount is locked at issuance from
/// the row effective on IssueDate. No row configured → no VAT is charged.
/// </summary>
[ApiController]
[Route("api/settings/vat-rates")]
public sealed class VatRatesController(AppDbContext dbContext, ICurrentUserContext currentUser) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.PolicyReadOrSettingsWrite)]
    public async Task<ActionResult<IReadOnlyList<VatRateDto>>> List(CancellationToken ct)
    {
        var rates = await dbContext.VatRates
            .AsNoTracking()
            .OrderByDescending(r => r.EffectiveFrom)
            .Select(r => new VatRateDto(r.Id, r.RatePercent, r.EffectiveFrom, r.EffectiveTo))
            .ToListAsync(ct);

        return Ok(rates);
    }

    [HttpPost]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<VatRateDto>> SetRate(SetVatRateRequest request, CancellationToken ct)
    {
        // 0 is allowed (a legislated zero-rate period is a real thing); a negative or absurd rate
        // is a typo, and a rate above 100% would bill the customer more tax than the service.
        if (request.RatePercent < 0 || request.RatePercent > 100)
        {
            return ValidationProblem("درصد مالیات بر ارزش افزوده باید بین ۰ تا ۱۰۰ باشد.");
        }

        // Never update a prior rate row in place — close it, then insert the new one, so
        // Policy.VatAmount locked at past issuances stays meaningful.
        var previous = await dbContext.VatRates
            .Where(r => r.EffectiveTo == null && r.EffectiveFrom < request.EffectiveFrom)
            .FirstOrDefaultAsync(ct);
        if (previous is not null)
        {
            previous.EffectiveTo = request.EffectiveFrom.AddDays(-1);
        }

        var rate = new VatRate
        {
            AgencyId = currentUser.ActiveOrganizationId,
            RatePercent = request.RatePercent,
            EffectiveFrom = request.EffectiveFrom,
        };
        dbContext.VatRates.Add(rate);
        await dbContext.SaveChangesAsync(ct);

        return Ok(new VatRateDto(rate.Id, rate.RatePercent, rate.EffectiveFrom, rate.EffectiveTo));
    }

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });
}

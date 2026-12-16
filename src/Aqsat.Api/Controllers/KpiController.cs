using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>One marketer's sales in the KPI period.</summary>
public sealed record KpiMarketerRow(Guid? MarketerId, string Name, int PolicyCount, decimal TotalReceivable);

/// <summary>«داشبورد مدیر» — headline KPIs for a period. Collection rate is collected ÷ due over
/// installments falling due in the period; renewal rate is converted ÷ closed renewal watches whose
/// current policy expired in the period.</summary>
public sealed record KpiDashboardDto(
    DateOnly From, DateOnly To,
    decimal DueInPeriod, decimal CollectedOfDue, decimal? CollectionRatePercent,
    decimal OverdueOpen, int OverdueInstallmentCount,
    int RenewalsConverted, int RenewalsLost, decimal? RenewalRatePercent,
    int PoliciesIssued, decimal SalesTotal,
    IReadOnlyList<KpiMarketerRow> Marketers);

[ApiController]
[Route("api/kpi")]
[Authorize(Policy = Permissions.FinanceRead)]
public sealed class KpiController(AppDbContext dbContext, TimeProvider timeProvider) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<KpiDashboardDto>> Get([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct)
    {
        var today = IranClock.Today(timeProvider);
        var end = to ?? today;
        var start = from ?? end.AddDays(-29);
        if (start > end)
        {
            return BadRequest(new ProblemDetails { Status = 400, Title = "تاریخ شروع نباید بعد از تاریخ پایان باشد." });
        }

        var due = await dbContext.Installments.AsNoTracking()
            .Where(i => i.DueDate >= start && i.DueDate <= end && i.Policy.Status != PolicyStatus.Cancelled)
            .Select(i => new { i.Amount, i.PaidAmount })
            .ToListAsync(ct);
        var dueTotal = due.Sum(i => i.Amount);
        var collected = due.Sum(i => Math.Min(i.PaidAmount, i.Amount));

        var overdue = await dbContext.Installments.AsNoTracking()
            .Where(i => i.Status != InstallmentStatus.Settled && i.DueDate < today && i.Amount > i.PaidAmount
                && i.Policy.Status != PolicyStatus.Cancelled)
            .Select(i => i.Amount - i.PaidAmount)
            .ToListAsync(ct);

        var renewals = await dbContext.RenewalWatches.AsNoTracking()
            .Where(w => w.CurrentExpiryDate >= start && w.CurrentExpiryDate <= end
                && (w.Status == RenewalWatchStatus.Converted || w.Status == RenewalWatchStatus.Lost))
            .Select(w => w.Status)
            .ToListAsync(ct);
        var converted = renewals.Count(s => s == RenewalWatchStatus.Converted);
        var lost = renewals.Count - converted;

        var policies = await dbContext.Policies.AsNoTracking()
            .Where(p => p.IssueDate >= start && p.IssueDate <= end && p.Status != PolicyStatus.Cancelled)
            .Select(p => new { p.MarketerId, MarketerName = p.Marketer != null ? p.Marketer.FullName : null, p.NetPremium, p.Levies, p.ServiceFee })
            .ToListAsync(ct);

        var marketers = policies
            .GroupBy(p => new { p.MarketerId, p.MarketerName })
            // The issued volume the customer actually owes — premium + statutory levies + the
            // agency's fee — so this KPI matches TotalReceivable and the installment schedule.
            .Select(g => new KpiMarketerRow(g.Key.MarketerId, g.Key.MarketerName ?? "بدون بازاریاب", g.Count(), g.Sum(p => p.NetPremium + p.Levies + p.ServiceFee)))
            .OrderByDescending(r => r.TotalReceivable)
            .ToList();

        return Ok(new KpiDashboardDto(
            start, end,
            dueTotal, collected, dueTotal == 0 ? null : Math.Round(collected * 100 / dueTotal, 1),
            overdue.Sum(), overdue.Count,
            converted, lost, renewals.Count == 0 ? null : Math.Round(converted * 100m / renewals.Count, 1),
            policies.Count, policies.Sum(p => p.NetPremium + p.Levies + p.ServiceFee),
            marketers));
    }
}

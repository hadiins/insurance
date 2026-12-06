using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Commission;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// Marketer assignment on a policy. Part of <see cref="PoliciesController"/>; routes, DI and
/// attributes live on the main declaration. The assignment lives on Policy.MarketerId (a customer
/// file has no marketer of its own — the marketer panel derives its customers from their policies),
/// and the commission ledger is regenerated from the new marketer's rate so the policy file, the
/// marketer panel and the P&amp;L agree on who earns what.
/// </summary>
public sealed partial class PoliciesController
{
    /// <summary>
    /// The issuance form's and the policy file's marketer picker. Pass policyId to get the rate
    /// effective on that policy's issue date (the file's correction flow), or insuranceLineId +
    /// onDate for a policy that does not exist yet (the wizard, whose issue date is user-editable).
    /// </summary>
    [HttpGet("marketer-options")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<IReadOnlyList<MarketerOptionDto>>> MarketerOptions(
        [FromQuery] Guid? insuranceLineId, [FromQuery] Guid? policyId, [FromQuery] DateOnly? onDate,
        CancellationToken ct)
    {
        Guid? lineId = insuranceLineId;
        var rateDate = onDate ?? IranClock.Today();

        if (policyId is { } policyKey)
        {
            var policy = await dbContext.Policies.AsNoTracking()
                .Where(p => p.Id == policyKey)
                .Select(p => new { p.InsuranceLineId, p.IssueDate })
                .FirstOrDefaultAsync(ct);
            if (policy is null)
            {
                return NotFound();
            }

            lineId = policy.InsuranceLineId;
            rateDate = policy.IssueDate;
        }

        if (lineId is null)
        {
            return ValidationProblem("رشتهٔ بیمه مشخص نشده است.");
        }

        var marketers = await dbContext.Marketers.AsNoTracking()
            .Where(m => m.IsActive)
            .OrderBy(m => m.FullName)
            .Select(m => new { m.Id, m.FullName })
            .ToListAsync(ct);

        // One row per marketer: the newest rate whose window covers rateDate. Ordered descending
        // then grouped first, so a rate change mid-year never returns the closed row first.
        var rates = await dbContext.MarketerRates.AsNoTracking()
            .Where(r => r.InsuranceLineId == lineId
                && r.EffectiveFrom <= rateDate
                && (r.EffectiveTo == null || r.EffectiveTo >= rateDate))
            .OrderByDescending(r => r.EffectiveFrom)
            .Select(r => new { r.MarketerId, r.RatePercent })
            .ToListAsync(ct);
        var rateByMarketer = rates
            .GroupBy(r => r.MarketerId)
            .ToDictionary(g => g.Key, g => g.First().RatePercent);

        var result = marketers
            .Select(m => new MarketerOptionDto(
                m.Id, m.FullName, rateByMarketer.TryGetValue(m.Id, out var rate) ? rate : null))
            .ToList();

        return Ok(result);
    }

    /// <summary>
    /// Assigns, changes, or clears (MarketerId = null) the policy's marketer. Blocked once any
    /// commission slice has actually been PAID to the current marketer: payout history is
    /// immutable. Unpaid slices are re-derived — and, when the policy is already scheduled but has
    /// no ledger yet (the rate was added only after issuance), created — from the new marketer's
    /// active rate, with the same «downShare + Σ instShare == totalCommission» guard the
    /// installment-edit path relies on. Clearing the marketer forfeits unpaid slices instead of
    /// leaving payable money with nobody.
    /// </summary>
    [HttpPut("{id:guid}/marketer")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult> SetMarketer(Guid id, SetPolicyMarketerRequest request, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.Status == PolicyStatus.Cancelled)
        {
            return ValidationProblem("بیمه‌نامهٔ لغوشده قابل تخصیص بازاریاب نیست.");
        }

        // A no-op only when there is nothing to repair — re-picking the same marketer whose rate
        // was never locked (assigned at issuance before the rate existed) must still apply it.
        if (request.MarketerId == policy.MarketerId
            && (request.MarketerId is null || policy.MarketerRatePercent is not null))
        {
            return NoContent();
        }

        var entries = await dbContext.CommissionEntries
            .Where(c => c.PolicyId == id)
            .ToListAsync(ct);
        if (entries.Any(c => c.Status == CommissionStatus.Paid))
        {
            return ValidationProblem(
                "پورسانت این بیمه‌نامه قبلاً به بازاریاب پرداخت شده و تخصیص آن قابل تغییر نیست.");
        }

        decimal? ratePercent = null;
        if (request.MarketerId is { } marketerId)
        {
            var marketerActive = await dbContext.Marketers.AsNoTracking()
                .AnyAsync(m => m.Id == marketerId && m.IsActive, ct);
            if (!marketerActive)
            {
                return ValidationProblem("بازاریاب فعال انتخاب‌شده یافت نشد.");
            }

            // A correction is acted on today, so today's rate is what gets locked — the
            // issue-date rate may predate a marketer who was only added later.
            var today = IranClock.Today();
            ratePercent = await dbContext.MarketerRates.AsNoTracking()
                .Where(r => r.MarketerId == marketerId && r.InsuranceLineId == policy.InsuranceLineId
                    && r.EffectiveFrom <= today && (r.EffectiveTo == null || r.EffectiveTo >= today))
                .OrderByDescending(r => r.EffectiveFrom)
                .Select(r => (decimal?)r.RatePercent)
                .FirstOrDefaultAsync(ct);
            if (ratePercent is null)
            {
                return ValidationProblem(
                    "برای این بازاریاب در رشتهٔ بیمهٔ این بیمه‌نامه نرخ پورسانت فعالی تعریف نشده است؛ ابتدا در «بازاریاب‌ها و پورسانت» نرخ را ثبت کنید.");
            }
        }

        policy.MarketerId = request.MarketerId;
        policy.MarketerRatePercent = ratePercent;

        if (request.MarketerId is null || ratePercent is null)
        {
            // No marketer, no earnable commission: forfeit (never delete) every slice that has
            // not been paid out yet. Paid is impossible here (blocked above).
            foreach (var entry in entries.Where(e =>
                e.Status is CommissionStatus.Pending or CommissionStatus.Payable))
            {
                entry.Status = CommissionStatus.Forfeited;
            }
        }
        else
        {
            var installments = await dbContext.Installments.AsNoTracking()
                .Where(i => i.PolicyId == id)
                .OrderBy(i => i.SeqNo)
                .Select(i => new { i.Id, i.Amount, i.Status })
                .ToListAsync(ct);

            if (installments.Count == 0 || policy.TotalReceivable <= 0)
            {
                // Unscheduled policy (no installments to prorate against) — only the owner of the
                // future slices changes; the schedule step generates them at this rate.
                foreach (var entry in entries)
                {
                    entry.MarketerId = request.MarketerId.Value;
                    entry.RatePercent = ratePercent.Value;
                }
            }
            else
            {
                var downPaymentReceived = policy.DownPayment > 0 && await dbContext.Payments.AsNoTracking()
                    .AnyAsync(p => p.InstallmentIdHint == id && p.Method == DownPaymentMethod && !p.IsDeleted, ct);
                var occurredAt = DateTimeOffset.UtcNow;

                var slices = CommissionGenerator.Generate(
                    policy.NetPremium, ratePercent.Value, policy.TotalReceivable,
                    policy.DownPayment, installments.Select(i => (i.Id, i.Amount)).ToList());

                foreach (var slice in slices)
                {
                    // Status follows the money already received: a down-payment slice is payable
                    // when its receipt exists, an installment slice when that installment settled.
                    var payable = slice.InstallmentId is null
                        ? downPaymentReceived
                        : installments.First(i => i.Id == slice.InstallmentId).Status
                            == InstallmentStatus.Settled;

                    var entry = entries.FirstOrDefault(e => e.InstallmentId == slice.InstallmentId);

                    if (entry is null)
                    {
                        // The policy is already scheduled but has no slice for this installment
                        // (its marketer rate was missing at generation time). Create it now.
                        dbContext.CommissionEntries.Add(new CommissionEntry
                        {
                            AgencyId = policy.AgencyId,
                            MarketerId = request.MarketerId.Value,
                            PolicyId = policy.Id,
                            InstallmentId = slice.InstallmentId,
                            BasePortion = slice.BasePortion,
                            RatePercent = ratePercent.Value,
                            Amount = slice.Amount,
                            Status = payable ? CommissionStatus.Payable : CommissionStatus.Pending,
                            EligibleAt = payable ? occurredAt : null,
                        });
                        continue;
                    }

                    entry.MarketerId = request.MarketerId.Value;
                    entry.RatePercent = ratePercent.Value;
                    entry.BasePortion = slice.BasePortion;
                    entry.Amount = slice.Amount;

                    // Un-assigning forfeited these; re-assigning the same policy is the one way
                    // back, and only unpaid slices can be revived (Paid is blocked above).
                    if (entry.Status == CommissionStatus.Forfeited)
                    {
                        entry.Status = payable ? CommissionStatus.Payable : CommissionStatus.Pending;
                        entry.EligibleAt = payable ? occurredAt : null;
                    }
                }
            }
        }

        await dbContext.SaveChangesAsync(ct);
        return NoContent();
    }
}

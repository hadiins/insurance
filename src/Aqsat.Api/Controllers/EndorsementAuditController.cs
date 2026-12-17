using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Reports;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// «گزارش الحاقیه‌های نقدی» — یک گزارش فقط‌خواندنی برای بیمه‌نامه‌های نقدیِ دارای الحاقیه.
///
/// چرا لازم است: بیمه‌نامهٔ نقدی قسط و زمان‌بندی ندارد. الحاقیه‌ای که مبلغ کل را بالا می‌برد،
/// بیمه‌نامه‌ای که کامل پرداخت شده بود را بی‌آنکه چیزی روی پرونده عوض شود بدهکار می‌کند، و سهم
/// پورسانتِ «کل بیمه‌نامه» همچنان بر پایهٔ حق بیمهٔ قدیمی می‌ماند. این گزارش هر دو را یک‌جا
/// نشان می‌دهد تا پیش از تغییر قواعد پول، وضعیت داده‌های موجود روشن باشد.
///
/// این اندپوینت هیچ داده‌ای را تغییر نمی‌دهد: فقط خواندن و جمع‌زدن. تصمیم دربارهٔ اصلاح ردیف‌ها
/// با کاربر است و باید جداگانه تأیید شود.
/// </summary>
[ApiController]
[Route("api/reports/endorsement-audit")]
[Authorize(Policy = Permissions.FinanceRead)]
public sealed class EndorsementAuditController(AppDbContext dbContext) : ControllerBase
{
    private const int MaxRows = 1000;

    [HttpGet]
    public async Task<ActionResult<EndorsementAuditReportDto>> Get(CancellationToken ct)
    {
        // Cancelled policies are left out on the same rule every other report follows: their
        // pending commission was forfeited and nothing on them is collectible, so a "debtor" row
        // for one would be noise nobody can act on.
        var policies = await dbContext.Policies.AsNoTracking()
            .Where(p => !p.IsDeleted
                && !p.IsInstallment
                && p.Status != PolicyStatus.Cancelled
                && dbContext.Endorsements.Any(e => e.PolicyId == p.Id && !e.IsDeleted))
            .OrderBy(p => p.PolicyNumber)
            .Select(p => new
            {
                p.Id,
                p.PolicyNumber,
                CustomerFullName = p.Customer.FullName,
                p.IssueDate,
                p.Status,
                p.TotalReceivable,
                p.NetPremium,
                p.AgencyCommissionPercent,
            })
            .Take(MaxRows)
            .ToListAsync(ct);

        if (policies.Count == 0)
        {
            return Ok(EmptyReport());
        }

        var ids = policies.Select(p => p.Id).ToList();

        // Receipts on a cash policy always carry the policy id in InstallmentIdHint (the full-payment
        // path and the import both do), so one grouped read covers every collection rule the system
        // has ever written — down payment included, since its own Payment row is part of the sum.
        var collectedByPolicy = await dbContext.Payments.AsNoTracking()
            .Where(p => ids.Contains(p.InstallmentIdHint) && !p.IsDeleted && p.Amount > 0m
                && p.Method != WellKnownPaymentMethods.CancellationRefund
                && p.Method != WellKnownPaymentMethods.CancellationRefundReversal)
            .GroupBy(p => p.InstallmentIdHint)
            .Select(g => new { PolicyId = g.Key, Amount = g.Sum(x => x.Amount) })
            .ToDictionaryAsync(x => x.PolicyId, x => x.Amount, ct);

        // Receipts the operator explicitly tied to a document — the stored endorsement relationship,
        // not a date estimate. They are a subset of `collectedByPolicy`, shown separately so the
        // report can distinguish "money in" from "money allocated to an endorsement".
        var endorsementCollectedByPolicy = await dbContext.Payments.AsNoTracking()
            .Where(p => ids.Contains(p.InstallmentIdHint) && p.EndorsementId != null && !p.IsDeleted
                && p.Amount > 0m
                && p.Method != WellKnownPaymentMethods.CancellationRefund
                && p.Method != WellKnownPaymentMethods.CancellationRefundReversal)
            .GroupBy(p => p.InstallmentIdHint)
            .Select(g => new { PolicyId = g.Key, Amount = g.Sum(x => x.Amount) })
            .ToDictionaryAsync(x => x.PolicyId, x => x.Amount, ct);

        var endorsements = await dbContext.Endorsements.AsNoTracking()
            .Where(e => ids.Contains(e.PolicyId) && !e.IsDeleted)
            .Select(e => new
            {
                e.Id,
                e.EndorsementNo,
                e.Type,
                e.PolicyId,
                e.PremiumDelta,
                e.ServiceFeeDelta,
                e.LeviesDelta,
                e.CollectibleAmount,
            })
            .ToListAsync(ct);

        var endorsementsByPolicy = endorsements
            .GroupBy(e => e.PolicyId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Collected per DOCUMENT, keyed by the stored relationship — the remaining figure the
        // receipt form caps against comes from the same sum the endpoint re-checks.
        var collectedByEndorsement = await dbContext.Payments.AsNoTracking()
            .Where(p => p.EndorsementId != null && ids.Contains(p.InstallmentIdHint) && !p.IsDeleted
                && p.Amount > 0m
                && p.Method != WellKnownPaymentMethods.CancellationRefund
                && p.Method != WellKnownPaymentMethods.CancellationRefundReversal)
            .GroupBy(p => p.EndorsementId!.Value)
            .Select(g => new { EndorsementId = g.Key, Amount = g.Sum(x => x.Amount) })
            .ToDictionaryAsync(x => x.EndorsementId, x => x.Amount, ct);

        // Only the single full-policy slice counts: an installment slice cannot exist on a cash
        // policy, and a soft-deleted row would double-count a re-derived ledger.
        var commissionByPolicy = await dbContext.AgencyCommissionEntries.AsNoTracking()
            .Where(c => ids.Contains(c.PolicyId) && c.IsFullPolicySlice && !c.IsDeleted)
            .GroupBy(c => c.PolicyId)
            .Select(g => new { PolicyId = g.Key, Amount = g.Sum(x => x.Amount) })
            .ToDictionaryAsync(x => x.PolicyId, x => x.Amount, ct);

        var releasedCommissionByPolicy = await dbContext.AgencyCommissionEntries.AsNoTracking()
            .Where(c => ids.Contains(c.PolicyId) && c.IsFullPolicySlice && !c.IsDeleted)
            .GroupBy(c => c.PolicyId)
            .Select(g => new { PolicyId = g.Key, Amount = g.Sum(x => x.ReleasedAmount) })
            .ToDictionaryAsync(x => x.PolicyId, x => x.Amount, ct);

        var rows = new List<EndorsementAuditRowDto>(policies.Count);

        foreach (var policy in policies)
        {
            var policyEndorsements = endorsementsByPolicy.GetValueOrDefault(policy.Id) ?? [];
            var collected = collectedByPolicy.GetValueOrDefault(policy.Id);
            var outstanding = policy.TotalReceivable - collected;
            var recordedCommission = commissionByPolicy.GetValueOrDefault(policy.Id);

            // The commission the CURRENT premium deserves. Null when the agency rate was never set:
            // an imported policy with no rate has no comparable expectation, and inventing one would
            // manufacture a gap that does not exist.
            var expectedCommission = policy.AgencyCommissionPercent is { } ratePercent
                ? Math.Round(policy.NetPremium * ratePercent / 100m, 0, MidpointRounding.AwayFromZero)
                : (decimal?)null;

            var commissionGap = expectedCommission is { } expected
                ? Math.Max(0m, expected - recordedCommission)
                : 0m;

            var missingCollectible = policyEndorsements.Count(e => e.CollectibleAmount is null);

            rows.Add(new EndorsementAuditRowDto(
                policy.Id,
                policy.PolicyNumber,
                policy.CustomerFullName,
                policy.IssueDate,
                policy.Status.ToString(),
                policy.TotalReceivable,
                collected,
                endorsementCollectedByPolicy.GetValueOrDefault(policy.Id),
                outstanding,
                outstanding < 0m ? -outstanding : 0m,
                policyEndorsements.Count,
                policyEndorsements.Sum(e => e.PremiumDelta),
                policyEndorsements.Sum(e => e.ServiceFeeDelta),
                policyEndorsements.Sum(e => e.LeviesDelta),
                policyEndorsements.Sum(e => e.CollectibleAmount ?? 0m),
                missingCollectible,
                recordedCommission,
                releasedCommissionByPolicy.GetValueOrDefault(policy.Id),
                expectedCommission,
                commissionGap,
                EndorsementAuditClassifier.Flags(
                    outstanding, expectedCommission ?? recordedCommission, recordedCommission, missingCollectible),
                policyEndorsements
                    .Select(e =>
                    {
                        var collectedOnDocument = collectedByEndorsement.GetValueOrDefault(e.Id);
                        var collectible = e.CollectibleAmount ?? 0m;
                        return new EndorsementAuditLineDto(
                            e.Id, e.EndorsementNo, e.Type, collectible, collectedOnDocument,
                            Math.Max(0m, collectible - collectedOnDocument));
                    })
                    .OrderBy(e => e.EndorsementNo, StringComparer.Ordinal)
                    .ToList()));
        }

        // Money that needs a decision first: debtors, then unrecorded commission, then the rest.
        var ordered = rows
            .OrderByDescending(r => r.Outstanding > 0m)
            .ThenByDescending(r => r.CommissionGap > 0m)
            .ThenByDescending(r => r.CustomerCredit > 0m)
            .ThenBy(r => r.PolicyNumber, StringComparer.Ordinal)
            .ToList();

        return Ok(new EndorsementAuditReportDto(
            ordered.Count,
            ordered.Count(r => r.Outstanding > 0m),
            ordered.Sum(r => Math.Max(0m, r.Outstanding)),
            ordered.Count(r => r.CustomerCredit > 0m),
            ordered.Sum(r => r.CustomerCredit),
            ordered.Count(r => r.CommissionGap > 0m),
            ordered.Sum(r => r.CommissionGap),
            ordered.Sum(r => r.MissingCollectibleCount),
            ordered));
    }

    private static EndorsementAuditReportDto EmptyReport() =>
        new(0, 0, 0m, 0, 0m, 0, 0m, 0, []);
}

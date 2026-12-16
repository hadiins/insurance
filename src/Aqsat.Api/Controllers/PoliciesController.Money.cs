using System.Data;
using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Application.Endorsements;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// اصلاح مبلغ بیمه‌نامه — a premium typed wrong at issuance. The policy number already had a
/// correction path; the money did not, so the only remedy was «ابطال و صدور دوباره», which leaves a
/// cancelled file for a pure data-entry mistake.
///
/// The guard the whole rule rests on: NOTHING may have moved. No payment row of any kind (down
/// payment, cash receipt, installment payment) and no installment carrying PaidAmount. Once money is
/// in hand the amount is a promise to the customer, and the only correct route is the endorsement
/// path (الحاقیهٔ افزایش/کاهش حق بیمه) which keeps history and reallocates commissions slice by slice.
///
/// Everything derived is recomputed here, never accepted from the client: VAT from the rate in force
/// on the ISSUE date (the same lock the endorsement path uses), TotalReceivable from the parts, the
/// agency commission amount from the stored rate, the open installments by the issuance
/// distribution rule, and both commission ledgers through the endorsement reallocation helper. The
/// reason is mandatory and lands in the audit row.
/// </summary>
public sealed partial class PoliciesController
{
    [HttpPut("{id:guid}/premium")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<CorrectPolicyMoneyResultDto>> CorrectPolicyMoney(
        Guid id, [FromBody] CorrectPolicyMoneyRequest request, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.Status == PolicyStatus.Cancelled)
        {
            return ValidationProblem("بیمه‌نامهٔ باطل‌شده قابل اصلاح مبلغ نیست؛ بیمه‌نامهٔ درست را از نو صادر کنید.");
        }

        var reason = request.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ValidationProblem("ثبت دلیل اصلاح مبلغ الزامی است.");
        }

        // The audit description shares nvarchar(400) with the number; cap instead of failing the save.
        if (reason.Length > 200)
        {
            reason = reason[..200];
        }

        if (request.NetPremium <= 0m)
        {
            return ValidationProblem("حق بیمهٔ جدید باید مثبت باشد.");
        }

        if (request.ServiceFee < 0m || request.Levies < 0m)
        {
            return ValidationProblem("کارمزد و عوارض جدید نمی‌توانند منفی باشند.");
        }

        var installments = await dbContext.Installments
            .Where(i => i.PolicyId == id)
            .OrderBy(i => i.SeqNo)
            .ToListAsync(ct);

        var installmentIds = installments.Select(i => i.Id).ToList();
        var anyPayment = await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => !p.IsDeleted
                && (p.InstallmentIdHint == policy.Id || installmentIds.Contains(p.InstallmentIdHint)), ct);

        if (anyPayment)
        {
            return ValidationProblem(
                "روی این بیمه‌نامه پرداخت ثبت شده است؛ مبلغ فقط از راه الحاقیهٔ افزایش/کاهش حق بیمه قابل اصلاح است.");
        }

        if (installments.Any(i => i.PaidAmount > 0m))
        {
            return ValidationProblem(
                "روی اقساط این بیمه‌نامه مبلغی پرداخت شده است؛ مبلغ فقط از راه الحاقیه قابل اصلاح است.");
        }

        // The VAT rate is the one in force on the POLICY's issue date, not today's — an endorsement
        // must not retroactively apply a later budget law, and a correction is the same promise.
        var vatRatePercent = await dbContext.VatRates.AsNoTracking()
            .Where(r => r.EffectiveFrom <= policy.IssueDate
                && (r.EffectiveTo == null || r.EffectiveTo >= policy.IssueDate))
            .OrderByDescending(r => r.EffectiveFrom)
            .Select(r => (decimal?)r.RatePercent)
            .FirstOrDefaultAsync(ct);

        var newVat = VatCalculator.Amount(request.ServiceFee, vatRatePercent);
        var newTotal = request.NetPremium + request.Levies + request.ServiceFee + newVat;

        if (newTotal <= 0m)
        {
            return ValidationProblem("مبلغ کل جدید بیمه‌نامه باید مثبت باشد.");
        }

        if (installments.Count > 0)
        {
            var target = newTotal - policy.DownPayment;
            if (target < installments.Count)
            {
                return ValidationProblem(EndorsementCalculator.TargetTooSmallError);
            }

            var (amounts, redistributeError) = EndorsementCalculator.Redistribute(
                target, installments.Select(i => i.PaidAmount).ToList());
            if (redistributeError is not null)
            {
                return ValidationProblem(redistributeError);
            }

            for (var index = 0; index < installments.Count; index++)
            {
                installments[index].Amount = amounts![index];
                // No money is on any row (guarded above), so every installment is a clean unpaid row.
                installments[index].Status = InstallmentStatus.Unpaid;
            }
        }

        await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        policy.NetPremium = request.NetPremium;
        policy.ServiceFee = request.ServiceFee;
        policy.Levies = request.Levies;
        policy.VatAmount = newVat;
        // TotalReceivable is derived (NetPremium + Levies + ServiceFee + VatAmount) — never assigned.

        if (policy.AgencyCommissionPercent is { } agencyRate)
        {
            policy.AgencyCommissionAmount = request.NetPremium * agencyRate / 100m;
        }

        if (installments.Count > 0)
        {
            // Same ledger rebuild the endorsement path uses: Pending slices follow the new base,
            // earned ones never shrink.
            var (_, _, commissionError) = await ReallocateEndorsementCommissionsAsync(
                policy, installments, policy.NetPremium, newTotal, false, ct);
            if (commissionError is not null)
            {
                return ValidationProblem(commissionError);
            }
        }

        // Consumed by Policy.DescribeChange for this one save; never persisted on the entity.
        policy.MoneyCorrectionReason = reason;

        await dbContext.SaveChangesAsync(ct);
        policy.MoneyCorrectionReason = null;

        await tx.CommitAsync(ct);

        return Ok(new CorrectPolicyMoneyResultDto(
            policy.NetPremium, policy.ServiceFee, policy.Levies, policy.VatAmount, policy.TotalReceivable));
    }
}

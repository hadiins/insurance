using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Commission;
using Aqsat.Application.Common;
using Aqsat.Application.Numbering;
using Aqsat.Application.Schedule;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Numbering;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Risk;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Aqsat.Api.Controllers;

/// <summary>Full-payment recording for a policy. Part of <see cref="PoliciesController"/>; routes, DI and attributes live on the main declaration.</summary>
public sealed partial class PoliciesController
{
    /// <summary>Non-installment policies never generate Installment rows, so they have no
    /// per-installment settlement event to flip a commission slice payable on — this is that event,
    /// for the whole policy at once. Idempotent the same way RecordPaymentAsync is (rule 24):
    /// InstallmentIdHint = policy.Id is safe here since IsInstallment policies never reach
    /// GenerateScheduleAsync's own down-payment receipt, so there is no hint collision.</summary>
    [HttpPost("{id:guid}/record-full-payment")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    [Authorize(Policy = Permissions.PaymentWrite)]
    public async Task<ActionResult<RecordFullPaymentResultDto>> RecordFullPayment(
        Guid id, RecordFullPaymentRequest request, CancellationToken ct)
    {
        if (request.Amount <= 0)
        {
            return ValidationProblem("مبلغ پرداخت باید مثبت باشد.");
        }

        if (!PaymentDateValidator.IsValid(request.PaidOn))
        {
            return ValidationProblem(PaymentDateValidator.ErrorMessage);
        }

        // Same B16 rule as the installment receipt form — Method feeds report groupings.
        if (!WellKnownPaymentMethods.OperatorMethodLabels.Contains(request.Method))
        {
            return ValidationProblem("روش پرداخت نامعتبر است.");
        }

        var methodType = request.MethodType ?? PaymentMethod.Cash;
        var cashBoxId = methodType == PaymentMethod.Cheque && request.Cheque is not null
            ? request.Cheque.CashBoxId
            : request.CashBoxId;
        if (methodType == PaymentMethod.Cash && cashBoxId is null)
        {
            var boxes = await dbContext.CashBoxes.AsNoTracking().Where(c => c.IsActive)
                .OrderBy(c => c.Id).Select(c => (Guid?)c.Id).Take(2).ToListAsync(ct);
            if (boxes.Count != 1)
                return ValidationProblem(boxes.Count == 0
                    ? "برای پرداخت نقدی صندوق فعال انتخاب کنید."
                    : "چند صندوق فعال وجود دارد؛ صندوق پرداخت را انتخاب کنید.");
            cashBoxId = boxes[0];
        }
        var paymentShapeError = OperatorPaymentValidator.Validate(
            request.Method, methodType, cashBoxId, request.BankAccountId, request.Cheque);
        if (paymentShapeError is not null)
        {
            return ValidationProblem(paymentShapeError);
        }
        if (methodType == PaymentMethod.Cash && await CashBoxExistsAsync(cashBoxId!.Value, ct) is { } cashBoxError)
        {
            return ValidationProblem(cashBoxError);
        }
        if (methodType == PaymentMethod.BankTransfer && await BankAccountExistsAsync(request.BankAccountId!.Value, ct) is { } bankError)
        {
            return ValidationProblem(bankError);
        }

        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.Status is not (PolicyStatus.Active or PolicyStatus.PendingConfirmation))
        {
            return ValidationProblem("برای بیمه‌نامهٔ لغوشده یا نهایی‌نشده نمی‌توان پرداخت ثبت کرد.");
        }

        if (policy.IsInstallment)
        {
            return ValidationProblem("این بیمه‌نامه اقساطی است؛ از فرم ثبت پرداخت قسط استفاده کنید.");
        }

        if (request.Amount != policy.TotalReceivable)
        {
            return ValidationProblem("مبلغ پرداخت کامل باید دقیقاً برابر مبلغ کل بیمه‌نامه باشد.");
        }

        // Serialize the policy-scoped uniqueness check with the insert. The pre-check alone could
        // allow two requests with different dates to both create a full-policy receipt.
        await using var paymentTx = await dbContext.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);

        var existing = await dbContext.Payments.AsNoTracking().FirstOrDefaultAsync(
            p => p.InstallmentIdHint == policy.Id && p.Method != DownPaymentMethod && !p.IsDeleted, ct);
        if (existing is not null)
        {
            return Ok(new RecordFullPaymentResultDto(existing.Id, existing.Amount));
        }

        var existingSameSubmission = await dbContext.Payments.AsNoTracking().FirstOrDefaultAsync(
            p => p.InstallmentIdHint == policy.Id && p.PaidOn == request.PaidOn && p.Amount == request.Amount, ct);
        if (existingSameSubmission is not null)
        {
            return Ok(new RecordFullPaymentResultDto(existingSameSubmission.Id, existingSameSubmission.Amount));
        }

        var occurredAt = DateTimeOffset.UtcNow;
        var payment = new Payment
        {
            AgencyId = policy.AgencyId,
            CustomerId = policy.CustomerId,
            InstallmentIdHint = policy.Id,
            Amount = request.Amount,
            PaidOn = request.PaidOn,
            Method = request.Method,
            ReferenceNo = request.ReferenceNo,
            MethodType = methodType,
            CashBoxId = cashBoxId,
            BankAccountId = request.BankAccountId,
            RecordedByUserId = currentUser.UserId,
        };

        if (payment.MethodType == PaymentMethod.Cheque)
        {
            if (request.Cheque is null)
            {
                return ValidationProblem("برای پرداخت چکی، مشخصات چک الزامی است.");
            }

            var chequeError = ChequeDetailsValidator.Validate(request.Cheque)
                ?? await CashBoxExistsAsync(request.Cheque.CashBoxId, ct);
            if (chequeError is not null)
            {
                return ValidationProblem(chequeError);
            }

            dbContext.PaymentCheques.Add(new PaymentCheque
            {
                AgencyId = policy.AgencyId,
                Payment = payment,
                PolicyId = policy.Id,
                ChequeNumber = request.Cheque.ChequeNumber.Trim(),
                BankName = request.Cheque.BankName.Trim(),
                DueDate = request.Cheque.DueDate,
                PresenterName = request.Cheque.PresenterName.Trim(),
                CashBoxId = request.Cheque.CashBoxId,
                Status = CollateralStatus.Held,
            });
        }

        dbContext.Payments.Add(payment);

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = policy.AgencyId,
            UserId = currentUser.UserId,
            UserDisplayName = currentUser.DisplayName,
            EntityType = nameof(Payment),
            EntityId = payment.Id,
            PolicyId = policy.Id,
            Action = AuditAction.PaymentRecorded,
            Description = $"ثبت پرداخت کامل بیمه‌نامهٔ {policy.PolicyNumber}",
            OccurredAt = occurredAt,
            IpAddress = CurrentRequestContext.IpAddress,
        });

        // The single full-policy commission slice is created lazily here rather than at issuance
        // (docs-plan default: imported policies rarely have AgencyCommissionPercent set until the
        // agent backfills it via the PUT above, well after issuance) and immediately flipped
        // Payable, mirroring the down-payment slice's "money in hand = payable now" rule.
        if (policy.AgencyCommissionPercent is { } ratePercent)
        {
            var entry = await dbContext.AgencyCommissionEntries
                .FirstOrDefaultAsync(e => e.PolicyId == policy.Id && e.IsFullPolicySlice, ct);
            if (entry is null)
            {
                entry = new AgencyCommissionEntry
                {
                    AgencyId = policy.AgencyId,
                    PolicyId = policy.Id,
                    InstallmentId = null,
                    IsFullPolicySlice = true,
                    BasePortion = policy.NetPremium,
                    RatePercent = ratePercent,
                    Amount = Math.Round(policy.NetPremium * ratePercent / 100m, 0, MidpointRounding.AwayFromZero),
                    Status = CommissionStatus.Pending,
                };
                dbContext.AgencyCommissionEntries.Add(entry);
            }

            if (entry.Status == CommissionStatus.Pending)
            {
                entry.Status = CommissionStatus.Payable;
                entry.EligibleAt = occurredAt;
            }
        }

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            foreach (var entry in dbContext.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
            {
                entry.State = EntityState.Detached;
            }

            var raced = await dbContext.Payments.AsNoTracking().FirstOrDefaultAsync(
                p => p.InstallmentIdHint == policy.Id && p.PaidOn == request.PaidOn && p.Amount == request.Amount, ct);
            if (raced is not null)
            {
                return Ok(new RecordFullPaymentResultDto(raced.Id, raced.Amount));
            }

            return ValidationProblem("خطای پایگاه‌داده هنگام ثبت پرداخت.");
        }

        await paymentTx.CommitAsync(ct);
        return Ok(new RecordFullPaymentResultDto(payment.Id, payment.Amount));
    }
}

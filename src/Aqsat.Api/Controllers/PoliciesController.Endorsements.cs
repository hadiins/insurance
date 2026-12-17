using System.Data;
using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Commission;
using Aqsat.Application.Common;
using Aqsat.Application.Endorsements;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// docs/PHASE-1-SPEC.md §2.6 — الحاقیه. Preview and save run the exact same plan builder: the form
/// shows the numbers the save will write, never an approximation. Money fields, the installment
/// schedule and both commission ledgers are one unit of work (Serializable transaction), because a
/// premium change that lands in Policy but not in the installments is a permanently wrong customer
/// balance.
/// </summary>
public sealed partial class PoliciesController
{
    private const int EndorsementNoMaxLength = 40;

    /// <summary>A feed, not a report: the notifications page asks for what needs action today, so
    /// the oldest 50 open documents are enough to fill it.</summary>
    private const int UnpaidEndorsementLimit = 50;

    private const string FrozenSlicesError =
        "همهٔ سهم‌های پورسانت این بیمه‌نامه پرداخت‌شده/قابل‌پرداخت شده‌اند و تغییر مبلغ قابل اعمال نیست.";

    private const string PaidCommissionTooHighError =
        "پورسانت پرداخت‌شدهٔ این بیمه‌نامه از مبلغ جدید بیشتر است؛ تغییر به‌صورت دستی بررسی شود.";

    private sealed record EndorsementPlan(Endorsement Entity, EndorsementResultDto Result);

    [HttpPost("{id:guid}/endorsements/preview")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<EndorsementResultDto>> PreviewEndorsement(
        Guid id, CreateEndorsementRequest request, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        // The plan mutates tracked entities only in memory; this endpoint never calls SaveChanges.
        var (plan, error) = await PlanEndorsementAsync(policy, request, ct);
        return error is not null ? ValidationProblem(error) : Ok(plan!.Result);
    }

    [HttpPost("{id:guid}/endorsements")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<EndorsementResultDto>> CreateEndorsement(
        Guid id, CreateEndorsementRequest request, CancellationToken ct)
    {
        // Serialize the number check, the installment redistribution and the commission rewrite —
        // two operators endorsing the same policy at once must not both compute from the same
        // pre-endorsement state.
        await using var tx = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, ct);

        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (request.RowVersion is { Length: > 0 } rowVersion
            && !string.Equals(rowVersion, Convert.ToBase64String(policy.RowVersion), StringComparison.Ordinal))
        {
            return ValidationProblem(
                "این بیمه‌نامه همزمان توسط کاربر دیگری تغییر کرده است. اطلاعات را دوباره بارگذاری کنید.");
        }

        var (plan, error) = await PlanEndorsementAsync(policy, request, ct);
        if (error is not null)
        {
            return ValidationProblem(error);
        }

        dbContext.Endorsements.Add(plan!.Entity);
        var isCancel = EndorsementTypes.IsCancelPolicy(plan.Entity.Type);
        if (isCancel)
        {
            var reason = $"ابطال با الحاقیه {plan.Entity.EndorsementNo}: {plan.Entity.Description}";
            // Pass amount/date/method from the validated plan so the outbound Payment row
            // (Amount = -RefundAmount) is recorded in the same transaction as the
            // endorsement + cancellation. The Apply helper creates the Payment row and
            // an audit entry before the shared SaveChanges below, turning the refund
            // into a real outflow through the agency's cash box / bank account.
            var refundAmount = plan.Entity.RefundAmount ?? 0m;
            var refundPaidOn = plan.Entity.RefundPaidOn ?? DateOnly.FromDateTime(DateTime.UtcNow);
            var refundMethodType = request.RefundMethodType == "BankTransfer" ? "BankTransfer" : "Cash";
            var refundCashBoxId = request.RefundCashBoxId;
            var refundBankAccountId = request.RefundBankAccountId;
            if (refundAmount > 0m && refundMethodType == "Cash" && refundCashBoxId is null)
            {
                var boxes = await dbContext.CashBoxes.AsNoTracking().Where(c => c.IsActive)
                    .OrderBy(c => c.Id).Select(c => (Guid?)c.Id).Take(2).ToListAsync(ct);
                if (boxes.Count == 1) refundCashBoxId = boxes[0];
                else if (boxes.Count == 0)
                    return ValidationProblem("برای پرداخت برگشتی نقدی، صندوق فعال ثبت کنید.");
                else
                    return ValidationProblem("چند صندوق فعال وجود دارد؛ صندوق پرداخت برگشتی را انتخاب کنید.");
            }
            if (refundAmount > 0m && refundMethodType == "BankTransfer" && refundBankAccountId is null)
                return ValidationProblem("برای برگشت بانکی، حساب بانکی را انتخاب کنید.");
            // The refund Payment FKs to the Endorsement, so the endorsement must exist in the
            // database first: flush it (and the plain cancellation mutations happen in the
            // second SaveChanges, inside the same serializable transaction).
            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                return ValidationProblem(
                    "شمارهٔ الحاقیه تکراری است یا ذخیره همزمان انجام شد. صفحه را دوباره بارگذاری و تلاش کنید.");
            }
            var applyError = await ApplyCancelEndorsementAsync(
                policy.Id, reason, refundAmount, refundPaidOn,
                refundCashBoxId, refundBankAccountId,
                refundMethodType, request.RefundReferenceNo, plan.Entity.Id, plan.Entity.IssueDate, ct);
            if (applyError is not null) return ValidationProblem(applyError);
        }
        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return ValidationProblem(
                "شمارهٔ الحاقیه تکراری است یا ذخیره همزمان انجام شد. صفحه را دوباره بارگذاری و تلاش کنید.");
        }

        // A cash policy has no schedule to re-open, so its single commission slice has to be
        // re-derived right here. Without this the endorsement raises the premium and the slice keeps
        // the old base for ever — the «پورسانت افزایش ثبت نشده» gap the audit report had to flag.
        // Cancelled policy: skip re-derivation so the forfeited slice stays forfeited.
        if (!policy.IsInstallment && !isCancel)
        {
            var collected = await PolicyCollectedAsync(policy.Id, ct);
            await SyncCashPolicyCommissionAsync(policy, collected, DateTimeOffset.UtcNow, ct);
            await dbContext.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);

        return Ok(plan.Result with { Id = plan.Entity.Id });
    }

    /// <summary>
    /// دریافت مبلغ الحاقیه — «دریافت بر مبنای مانده». A cash policy has no installment to allocate
    /// against, so the receipt is capped twice: by what the policy still owes, and — when the operator
    /// names the document — by what that endorsement still owes. Both caps are read and written inside
    /// one Serializable transaction, so two operators taking cash at the same moment can never both
    /// pass the check and over-collect.
    ///
    /// The commission slice is released in proportion to the money collected (owner decision), so a
    /// partial receipt makes part of the commission Payable instead of all or nothing.
    /// </summary>
    [HttpPost("{id:guid}/endorsement-receipts")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    [Authorize(Policy = Permissions.PaymentWrite)]
    public async Task<ActionResult<ReceiveEndorsementPaymentResultDto>> ReceiveEndorsementPayment(
        Guid id, ReceiveEndorsementPaymentRequest request, CancellationToken ct)
    {
        if (request.Amount <= 0m)
        {
            return ValidationProblem("مبلغ دریافت باید مثبت باشد.");
        }

        if (!PaymentDateValidator.IsValid(request.PaidOn))
        {
            return ValidationProblem(PaymentDateValidator.ErrorMessage);
        }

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
            {
                return ValidationProblem(boxes.Count == 0
                    ? "برای پرداخت نقدی صندوق فعال انتخاب کنید."
                    : "چند صندوق فعال وجود دارد؛ صندوق پرداخت را انتخاب کنید.");
            }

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

        if (request.Cheque is not null && await CashBoxExistsAsync(request.Cheque.CashBoxId, ct) is { } chequeBoxError)
        {
            return ValidationProblem(chequeBoxError);
        }

        await using var tx = await dbContext.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, ct);

        // Idempotency (rule 24): a retried submission returns the original result rather than a
        // second receipt. The unique index on (AgencyId, ClientRequestId) is the final guard.
        if (request.ClientRequestId is { } clientRequestId)
        {
            var existing = await dbContext.Payments.AsNoTracking()
                .FirstOrDefaultAsync(p => p.ClientRequestId == clientRequestId && !p.IsDeleted, ct);
            if (existing is not null)
            {
                var policyRemaining = await PolicyRemainingAsync(existing.InstallmentIdHint, ct);

                // A retry shows the same picture as the original submission, including the released
                // commission that receipt produced. Returning 0 made the panel read «پورسانت
                // آزادشده ۰» for money that was in fact released.
                var releasedOnFile = await dbContext.AgencyCommissionEntries.AsNoTracking()
                    .Where(c => c.PolicyId == existing.InstallmentIdHint && c.IsFullPolicySlice && !c.IsDeleted)
                    .SumAsync(c => c.ReleasedAmount, ct);

                return Ok(new ReceiveEndorsementPaymentResultDto(
                    existing.Id, existing.Amount, policyRemaining,
                    existing.EndorsementId is { } existingEndorsementId
                        ? await EndorsementRemainingAsync(existingEndorsementId, ct)
                        : null,
                    releasedOnFile));
            }
        }

        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.IsInstallment)
        {
            return ValidationProblem("این بیمه‌نامه اقساطی است؛ دریافت را از فرم پرداخت قسط ثبت کنید.");
        }

        if (policy.Status is not (PolicyStatus.Active or PolicyStatus.PendingConfirmation))
        {
            return ValidationProblem("برای بیمه‌نامهٔ لغوشده یا نهایی‌نشده نمی‌توان دریافت ثبت کرد.");
        }

        var policyCollected = await PolicyCollectedAsync(policy.Id, ct);
        var policyRemainingBefore = policy.TotalReceivable - policyCollected;

        if (policyRemainingBefore <= 0m)
        {
            return ValidationProblem(policyRemainingBefore < 0m
                ? "بیمه‌نامه بستانکاری دارد؛ دریافت بیشتر نیازمند اصلاح الحاقیه است."
                : "ماندهٔ بیمه‌نامه صفر است؛ دریافت بیشتری لازم نیست.");
        }

        if (request.Amount > policyRemainingBefore)
        {
            return ValidationProblem("مبلغ دریافت از ماندهٔ بیمه‌نامه بیشتر است.");
        }

        Endorsement? endorsement = null;
        if (request.EndorsementId is { } endorsementId)
        {
            endorsement = await dbContext.Endorsements
                .FirstOrDefaultAsync(e => e.Id == endorsementId && e.PolicyId == policy.Id, ct);
            if (endorsement is null)
            {
                return ValidationProblem("الحاقیهٔ انتخاب‌شده برای این بیمه‌نامه یافت نشد.");
            }

            // Rows recorded before the column existed have no cap to check against — refusing is the
            // only honest answer, and the audit report lists exactly these rows for a decision.
            if (endorsement.CollectibleAmount is not { } collectible)
            {
                return ValidationProblem("مبلغ قابل دریافت این الحاقیه ثبت نشده است؛ ابتدا آن را تکمیل کنید.");
            }

            var endorsementCollected = await dbContext.Payments.AsNoTracking()
                .Where(p => p.EndorsementId == endorsement.Id && !p.IsDeleted)
                .SumAsync(p => p.Amount, ct);
            var endorsementRemaining = collectible - endorsementCollected;

            if (endorsementRemaining <= 0m)
            {
                return ValidationProblem("مبلغ قابل دریافت این الحاقیه قبلاً دریافت شده است.");
            }

            if (request.Amount > endorsementRemaining)
            {
                return ValidationProblem("مبلغ دریافت از ماندهٔ این الحاقیه بیشتر است.");
            }
        }

        var occurredAt = DateTimeOffset.UtcNow;
        var payment = new Payment
        {
            AgencyId = policy.AgencyId,
            CustomerId = policy.CustomerId,
            InstallmentIdHint = policy.Id,
            EndorsementId = endorsement?.Id,
            ClientRequestId = request.ClientRequestId,
            Amount = request.Amount,
            PaidOn = request.PaidOn,
            Method = request.Method,
            ReferenceNo = request.ReferenceNo,
            MethodType = methodType,
            CashBoxId = cashBoxId,
            BankAccountId = request.BankAccountId,
            RecordedByUserId = currentUser.UserId,
        };

        if (methodType == PaymentMethod.Cheque)
        {
            if (request.Cheque is null)
            {
                return ValidationProblem("برای پرداخت چکی، مشخصات چک الزامی است.");
            }

            var chequeError = ChequeDetailsValidator.Validate(request.Cheque);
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

        var releasedCommission = await SyncCashPolicyCommissionAsync(
            policy, policyCollected + request.Amount, occurredAt, ct);

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = policy.AgencyId,
            UserId = currentUser.UserId,
            UserDisplayName = currentUser.DisplayName,
            EntityType = nameof(Payment),
            EntityId = payment.Id,
            PolicyId = policy.Id,
            Action = AuditAction.PaymentRecorded,
            Description = endorsement is null
                ? $"دریافت ماندهٔ بیمه‌نامهٔ {policy.PolicyNumber}"
                : $"دریافت بابت الحاقیهٔ {endorsement.EndorsementNo} بیمه‌نامهٔ {policy.PolicyNumber}",
            OccurredAt = occurredAt,
            IpAddress = CurrentRequestContext.IpAddress,
        });

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            foreach (var entry in dbContext.ChangeTracker.Entries()
                .Where(e => e.State != EntityState.Unchanged).ToList())
            {
                entry.State = EntityState.Detached;
            }

            return ValidationProblem("خطای پایگاه‌داده هنگام ثبت دریافت.");
        }

        await tx.CommitAsync(ct);

        return Ok(new ReceiveEndorsementPaymentResultDto(
            payment.Id,
            payment.Amount,
            policyRemainingBefore - payment.Amount,
            endorsement is null ? (decimal?)null : await EndorsementRemainingAsync(endorsement.Id, ct),
            releasedCommission));
    }

    /// <summary>Positive receipts on a policy (down payment / full payment or its installments).
    /// Cancellation refunds are negative Payments and never count as collected money; the positive
    /// counter-payment recorded when a cancellation is reversed (برگشت وجه ابطال) is not customer
    /// money either — it only returns the refunded cash to the fund — so it is excluded by method.</summary>
    private async Task<decimal> PolicyCollectedAsync(Guid policyId, CancellationToken ct)
    {
        var installmentIds = dbContext.Installments.AsNoTracking()
            .Where(i => i.PolicyId == policyId).Select(i => i.Id);
        return await dbContext.Payments.AsNoTracking()
            .Where(p => !p.IsDeleted && p.Amount > 0m
                && p.Method != WellKnownPaymentMethods.CancellationRefundReversal
                && (p.InstallmentIdHint == policyId || installmentIds.Contains(p.InstallmentIdHint)))
            .SumAsync(p => p.Amount, ct);
    }

    private async Task<decimal> PolicyRemainingAsync(Guid policyId, CancellationToken ct)
    {
        var totals = await dbContext.Policies.AsNoTracking()
            .Where(p => p.Id == policyId)
            .Select(p => new
            {
                p.TotalReceivable,
                Collected = dbContext.Payments
                    .Where(x => x.InstallmentIdHint == policyId && !x.IsDeleted
                        && x.Method != WellKnownPaymentMethods.CancellationRefund
                        && x.Method != WellKnownPaymentMethods.CancellationRefundReversal)
                    .Sum(x => x.Amount),
            })
            .FirstOrDefaultAsync(ct);

        return totals is null ? 0m : totals.TotalReceivable - totals.Collected;
    }

    private async Task<decimal> EndorsementRemainingAsync(Guid endorsementId, CancellationToken ct)
    {
        var totals = await dbContext.Endorsements.AsNoTracking()
            .Where(e => e.Id == endorsementId)
            .Select(e => new
            {
                Collectible = e.CollectibleAmount ?? 0m,
                Collected = dbContext.Payments
                    .Where(x => x.EndorsementId == endorsementId && !x.IsDeleted
                        && x.Method != WellKnownPaymentMethods.CancellationRefund
                        && x.Method != WellKnownPaymentMethods.CancellationRefundReversal)
                    .Sum(x => x.Amount),
            })
            .FirstOrDefaultAsync(ct);

        return totals is null ? 0m : totals.Collectible - totals.Collected;
    }

    /// <summary>
    /// CancelPolicy plan — validates refund, collection, and commission locks, then
    /// builds the preview result without mutating tracked entities (preview only).
    /// </summary>
    private async Task<(EndorsementPlan? Plan, string? Error)> PlanCancelEndorsementAsync(
        Policy policy, CreateEndorsementRequest request, string type, string description, CancellationToken ct)
    {
        // مبلغ برگشتی می‌تواند صفر باشد: وقتی پوشش تمام شده یا وصول‌شده از سهم مدت
        // سپری‌شده بیشتر نیست، مشتری پولی برای گرفتن ندارد و اپراتور نباید مبلغ ساختگی
        // وارد کند. فقط null و منفی رد می‌شوند.
        if (request.RefundAmount is not { } refundAmount || refundAmount < 0m)
        {
            return (null, "برای ابطال بیمه‌نامه، مبلغ برگشتی را وارد کنید (صفر هم مجاز است).");
        }

        if (request.RefundPaidOn is not { } refundPaidOn)
        {
            return (null, "تاریخ پرداخت برگشتی الزامی است.");
        }

        // وصول‌شده فقط پرداخت‌های مثبت است؛ پرداخت منفی برگشت ابطال نباید از این جمع کم شود،
        // وگرنه سقف مبلغ برگشتی با خودش کوچک می‌شد.
        var collected = await PolicyCollectedAsync(policy.Id, ct);

        // روش برگشت در پیش‌نمایش هم اعتبارسنجی می‌شود تا پیش‌نمایش هیچ‌وقت چیزی را نشان ندهد
        // که ذخیره بعداً ردش کند: فقط نقدی/بانکی، با صندوق/حساب فعال مشخص.
        // برگشتی صفر پولی جابه‌جا نمی‌کند، پس صندوق/حساب هم لازم ندارد.
        var refundMethodType = string.IsNullOrWhiteSpace(request.RefundMethodType) ? "Cash" : request.RefundMethodType.Trim();
        if (refundMethodType is not ("Cash" or "BankTransfer"))
        {
            return (null, "روش برگشت پول نامعتبر است؛ فقط نقدی یا واریز بانکی می‌تواند باشد.");
        }
        if (refundAmount == 0m)
        {
            // هیچ خروجی نقدی ثبت نمی‌شود؛ فقط سند ابطال و بسته‌شدن اقساط.
        }
        else if (refundMethodType == "Cash")
        {
            if (request.RefundCashBoxId is not { } refundCashBoxId)
            {
                var boxes = await dbContext.CashBoxes.AsNoTracking().Where(c => c.IsActive)
                    .OrderBy(c => c.Id).Select(c => (Guid?)c.Id).Take(2).ToListAsync(ct);
                if (boxes.Count != 1)
                {
                    return (null, boxes.Count == 0
                        ? "برای پرداخت برگشتی نقدی، صندوق فعال ثبت کنید."
                        : "چند صندوق فعال وجود دارد؛ صندوق پرداخت برگشتی را انتخاب کنید.");
                }
            }
            else if (await CashBoxExistsAsync(request.RefundCashBoxId.Value, ct) is { } boxError)
            {
                return (null, boxError);
            }
        }
        else
        {
            if (request.RefundBankAccountId is not { } refundBankAccountId)
            {
                return (null, "برای برگشت بانکی، حساب بانکی را انتخاب کنید.");
            }
            if (await BankAccountExistsAsync(refundBankAccountId, ct) is { } bankError)
            {
                return (null, bankError);
            }
        }
        if (request.RefundReferenceNo is { Length: > 120 })
        {
            return (null, "شمارهٔ مرجع برگشت باید حداکثر ۱۲۰ کاراکتر باشد.");
        }

        if (refundAmount > collected)
        {
            return (null, "مبلغ برگشتی نمی‌تواند بیشتر از مبلغ وصول‌شده از مشتری باشد.");
        }

        // Installments: open ones will be closed at PaidAmount on save; preview shows the effect.
        var installments = await dbContext.Installments
            .Where(i => i.PolicyId == policy.Id)
            .OrderBy(i => i.SeqNo)
            .ToListAsync(ct);

        var installmentChanges = installments
            .Where(i => i.Status != InstallmentStatus.Settled)
            .Select(i => new EndorsementInstallmentChangeDto(
                i.Id, i.SeqNo, i.Amount, i.PaidAmount, i.PaidAmount, InstallmentStatus.Settled.ToString()))
            .ToList();

        var commissionBefore = await EndorsementCommissionTotalsAsync(policy.Id, ct);

        // Commissions in preview: Pending/Payable forfeited, zero after; Paid slices remain.
        var marketerEntries = await dbContext.CommissionEntries.AsNoTracking()
            .Where(c => c.PolicyId == policy.Id)
            .ToListAsync(ct);
        var marketerAfter = marketerEntries
            .Where(c => c.Status == CommissionStatus.Paid)
            .Sum(c => c.Amount);

        var agencyEntries = await dbContext.AgencyCommissionEntries.AsNoTracking()
            .Where(c => c.PolicyId == policy.Id)
            .ToListAsync(ct);
        var agencyAfter = agencyEntries
            .Where(c => c.Status == CommissionStatus.Paid)
            .Sum(c => c.Amount);
        var agencyReleasedAfter = agencyEntries
            .Where(c => c.Status == CommissionStatus.Paid)
            .Sum(c => c.ReleasedAmount);

        var commissionAfter = new EndorsementCommissionTotalsDto(marketerAfter, agencyAfter, agencyReleasedAfter);

        var warnings = new List<string>();
        // پیشنهاد برگشتی از مدت پوشش: فقط مازاد وصول‌شده بر سهم مدت سپری‌شده پیشنهاد می‌شود
        // (پرداخت کامل = سهم استفاده‌نشده، پرداخت ناقص = مازاد بر سهم سپری‌شده، حداقل صفر).
        // این فقط راهنمای فرم است؛ مبلغ ذخیره همان مبلغ اپراتور (`refundAmount`) می‌ماند و
        // تغییر دستی آزاد است.
        var (suggestedRefund, elapsedMonths, totalMonths, elapsedPremium) =
            CancellationRefundCalculator.Suggest(
                policy.TotalReceivable, collected,
                policy.StartDate, policy.EndDate, request.IssueDate);
        warnings.Add(
            $"پیشنهاد سیستم بر اساس {elapsedMonths:#,0} ماه از {totalMonths:#,0} ماه پوشش: " +
            $"سهم مدت سپری‌شده {elapsedPremium:#,0} تومان، وصول‌شده {collected:#,0} تومان، " +
            $"پیشنهاد برگشتی {suggestedRefund:#,0} تومان (مازاد وصول‌شده بر سهم سپری‌شده). " +
            (suggestedRefund == 0m
                ? "مبلغ صفر یعنی برگشتی لازم نیست و اپراتور می‌تواند ابطال را بدون پرداخت خروجی ثبت کند."
                : "مبلغ نهایی را اپراتور تأیید یا اصلاح می‌کند."));

        if (installmentChanges.Count > 0)
        {
            warnings.Add("اقساط باز هنگام ابطال بسته می‌شوند و مبلغ آن‌ها به پرداخت‌شدهٔ فعلی می‌رسد.");
        }
        if (policy.IsInstallment)
        {
            warnings.Add($"مبلغ وصول‌شدهٔ اقساطی: {collected:#,0} تومان؛ این مبلغ از مشتری گرفته شده و برگشت آن جدا ثبت می‌شود.");
        }
        else if (!policy.IsInstallment)
        {
            warnings.Add($"بیمه‌نامهٔ نقدی: وصول‌شده {collected:#,0} تومان؛ مبلغ برگشتی دستی {refundAmount:#,0} تومان ثبت می‌شود.");
        }

        var endorsementNo = request.EndorsementNo?.Trim();
        if (string.IsNullOrEmpty(endorsementNo))
        {
            endorsementNo = await SuggestEndorsementNumberAsync(policy, ct);
        }

        if (endorsementNo.Length > EndorsementNoMaxLength)
        {
            return (null, $"شمارهٔ الحاقیه باید حداکثر {EndorsementNoMaxLength} کاراکتر باشد.");
        }

        var duplicate = await dbContext.Endorsements.AsNoTracking()
            .IgnoreQueryFilters()
            .AnyAsync(e => e.AgencyId == policy.AgencyId && e.EndorsementNo == endorsementNo, ct);
        if (duplicate)
        {
            return (null, "این شمارهٔ الحاقیه قبلاً ثبت شده است.");
        }

        // Do not mutate policy money in preview
        var oldMoney = new EndorsementPolicyMoneyDto(policy.NetPremium, policy.ServiceFee, policy.Levies, policy.VatAmount, policy.TotalReceivable);

        var entity = new Endorsement
        {
            AgencyId = policy.AgencyId,
            PolicyId = policy.Id,
            EndorsementNo = endorsementNo,
            Type = type,
            IssueDate = request.IssueDate,
            PremiumDelta = 0m,
            ServiceFeeDelta = 0m,
            LeviesDelta = 0m,
            CollectibleAmount = 0m,
            AffectsInstallments = true,
            Description = description,
            RefundAmount = refundAmount,
            RefundPaidOn = refundPaidOn,
        };

        var result = new EndorsementResultDto(
            Guid.Empty,
            endorsementNo,
            type,
            request.IssueDate,
            0m, 0m, 0m,
            description,
            oldMoney,
            oldMoney,
            installmentChanges,
            commissionBefore,
            commissionAfter,
            warnings,
            RefundAmount: refundAmount,
            Collected: collected,
            SuggestedRefund: suggestedRefund,
            ElapsedMonths: elapsedMonths,
            TotalMonths: totalMonths,
            ElapsedPremium: elapsedPremium,
            ReceivableDebt: CancellationDebtCalculator.Debt(elapsedPremium, collected));

        return (new EndorsementPlan(entity, result), null);
    }

    /// <summary>
    /// Commits a CancelPolicy endorsement — the save path that preview showed.
    /// Forfeits pending commissions, closes open installments, and cancels the policy.
    /// </summary>
    private async Task<string?> ApplyCancelEndorsementAsync(Guid policyId, string cancellationReason, decimal refundAmount, DateOnly refundPaidOn, Guid? refundCashBoxId, Guid? refundBankAccountId, string refundMethodType, string? refundReferenceNo, Guid endorsementId, DateOnly cancelDate, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == policyId, ct);
        if (policy is null) return "بیمه‌نامه یافت نشد.";

        // Record the customer's debt before the open installments are closed at the paid amount:
        // the elapsed coverage share minus what was actually collected.
        AddCancellationReceivable(policy, cancelDate, collected: await PolicyCollectedAsync(policyId, ct));

        // Forfeit unpaid commissions (Pending and Payable); Paid slices are settled history.
        var marketerSlices = await dbContext.CommissionEntries
            .Where(c => c.PolicyId == policyId && (c.Status == CommissionStatus.Pending || c.Status == CommissionStatus.Payable))
            .ToListAsync(ct);
        foreach (var slice in marketerSlices) slice.Status = CommissionStatus.Forfeited;

        var agencySlices = await dbContext.AgencyCommissionEntries
            .Where(c => c.PolicyId == policyId && (c.Status == CommissionStatus.Pending || c.Status == CommissionStatus.Payable))
            .ToListAsync(ct);
        foreach (var slice in agencySlices) slice.Status = CommissionStatus.Forfeited;

        // Snapshot every installment's pre-cancellation amount (reopen restores the schedule from
        // it, and its presence marks a cancellation this version can safely reverse). Open
        // installments are then closed at what the customer actually paid.
        var installments = await dbContext.Installments
            .Where(i => i.PolicyId == policyId)
            .ToListAsync(ct);
        foreach (var inst in installments)
        {
            inst.PreCancellationAmount = inst.Amount;
            if (inst.Status == InstallmentStatus.Settled)
            {
                continue;
            }

            inst.Amount = inst.PaidAmount;
            inst.Status = InstallmentStatus.Settled;
        }

        policy.StatusBeforeCancellation = policy.Status;
        policy.Status = PolicyStatus.Cancelled;
        policy.CancelledAt = DateTimeOffset.UtcNow;
        policy.CancellationReason = cancellationReason;
        policy.StatusChangeAction = "cancel";
        policy.StatusChangeReason = cancellationReason;

        // Record a negative payment for the real cash outflow — this is what the user requested:
        // the refund amount debits the agency's cash box / bank account, producing an actual
        // outflow in the balance and movements views. The Amount is negative so the
        // CashFlowController.TotalIn / Balance arithmetic naturally subtracts it.
        // Method is set to "برگشت ابطال" to identify refund payments; MethodType drives
        // which of CashBoxId/BankAccountId applies and the cash‑flow breakdown.
        // مبلغ صفر یعنی هیچ پولی برنمی‌گردد: سند ابطال ثبت می‌شود ولی پرداخت خروجی ساخته
        // نمی‌شود، پس صندوق/حساب هم لازم نیست.
        var occurredAt = DateTimeOffset.UtcNow;
        if (refundAmount > 0m && refundMethodType == "Cash")
        {
            if (refundCashBoxId is not { } cashBoxId) return "برای پرداخت برگشتی نقدی، صندوق را انتخاب کنید.";
            var boxError = await CashBoxExistsAsync(cashBoxId, ct);
            if (boxError is not null) return boxError;
        }
        else if (refundAmount > 0m && refundMethodType == "BankTransfer")
        {
            if (refundBankAccountId is not { } accountId) return "برای برگشت بانکی، حساب بانکی را انتخاب کنید.";
            var accountError = await BankAccountExistsAsync(accountId, ct);
            if (accountError is not null) return accountError;
        }
        else if (refundAmount > 0m) return "روش برگشت پول نامعتبر است؛ فقط نقدی یا واریز بانکی می‌تواند باشد.";

        if (refundAmount > 0m)
        {
        var refundPayment = new Payment
        {
            AgencyId = policy.AgencyId,
            CustomerId = policy.CustomerId,
            InstallmentIdHint = policy.Id,
            EndorsementId = endorsementId,
            ClientRequestId = Guid.NewGuid(),
            Amount = -refundAmount,
            PaidOn = refundPaidOn,
            Method = WellKnownPaymentMethods.CancellationRefund,
            ReferenceNo = refundReferenceNo,
            MethodType = refundMethodType == "BankTransfer" ? PaymentMethod.BankTransfer : PaymentMethod.Cash,
            CashBoxId = refundMethodType == "Cash" ? refundCashBoxId : null,
            BankAccountId = refundMethodType == "BankTransfer" ? refundBankAccountId : null,
            RecordedByUserId = currentUser.UserId,
        };

        dbContext.Payments.Add(refundPayment);

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = policy.AgencyId,
            UserId = currentUser.UserId,
            UserDisplayName = currentUser.DisplayName,
            EntityType = nameof(Payment),
            EntityId = refundPayment.Id,
            PolicyId = policy.Id,
            Action = AuditAction.PaymentRecorded,
            Description = $"پرداخت برگشتی ابطال بیمه‌نامهٔ {policy.PolicyNumber}: {-refundAmount:#,0} تومان",
            OccurredAt = occurredAt,
            IpAddress = CurrentRequestContext.IpAddress,
        });
        }

        return null;
    }

    /// <summary>
    /// Validation → new money → installment redistribution → commission rewrite, all on the tracked
    /// entities. Returns a Persian error instead of throwing so both endpoints answer 400 with the
    /// exact rule that failed.
    /// </summary>
    private async Task<(EndorsementPlan? Plan, string? Error)> PlanEndorsementAsync(
        Policy policy, CreateEndorsementRequest request, CancellationToken ct)
    {
        if (!EndorsementTypes.IsValid(request.Type))
        {
            return (null, "نوع الحاقیه نامعتبر است.");
        }

        var type = request.Type.Trim();

        if (policy.Status != PolicyStatus.Active)
        {
            return (null, "الحاقیه فقط برای بیمه‌نامهٔ فعال ثبت می‌شود.");
        }

        if (request.IssueDate < policy.IssueDate || request.IssueDate > policy.EndDate)
        {
            return (null, "تاریخ صدور الحاقیه باید بین تاریخ صدور و تاریخ پایان بیمه‌نامه باشد.");
        }

        var description = request.Description?.Trim() ?? string.Empty;
        if (description.Length is < 3 or > 500)
        {
            return (null, "توضیح الحاقیه الزامی است و باید بین ۳ تا ۵۰۰ کاراکتر باشد.");
        }

        if (EndorsementTypes.IsCancelPolicy(type))
        {
            return await PlanCancelEndorsementAsync(policy, request, type, description, ct);
        }

        var hasMoneyDelta = request.PremiumDelta != 0m
            || request.ServiceFeeDelta != 0m
            || request.LeviesDelta != 0m;

        if (EndorsementTypes.IsInformationCorrection(type))
        {
            if (request.AffectsInstallments || hasMoneyDelta)
            {
                return (null, "اصلاح اطلاعات نباید مبلغی تغییر دهد و نباید بر اقساط اثر بگذارد.");
            }
        }
        else
        {
            if (!hasMoneyDelta)
            {
                return (null, "برای الحاقیهٔ مالی، حداقل یکی از مبلغ‌ها باید تغییر کند.");
            }

            var signError = ValidateEndorsementSign(type, request);
            if (signError is not null)
            {
                return (null, signError);
            }
        }

        if (policy.IsInstallment && hasMoneyDelta && !request.AffectsInstallments)
        {
            return (null, "هر تغییر مبلغی در بیمه‌نامهٔ اقساطی باید اقساط باز را بازمحاسبه کند.");
        }

        if (!policy.IsInstallment && request.AffectsInstallments)
        {
            return (null, "بیمه‌نامهٔ نقدی قسطی برای بازمحاسبه ندارد.");
        }

        var installments = await dbContext.Installments
            .Where(i => i.PolicyId == policy.Id)
            .OrderBy(i => i.SeqNo)
            .ToListAsync(ct);

        if (policy.IsInstallment && policy.InstallmentCount == 0)
        {
            return (null, "این بیمه‌نامه هنوز زمان‌بندی نشده است؛ ابتدا اقساط را تولید کنید.");
        }

        var oldNetPremium = policy.NetPremium;
        var oldServiceFee = policy.ServiceFee;
        var oldLevies = policy.Levies;
        var oldVat = policy.VatAmount;
        var oldTotal = policy.TotalReceivable;

        var newNetPremium = oldNetPremium + request.PremiumDelta;
        var newServiceFee = oldServiceFee + request.ServiceFeeDelta;
        var newLevies = oldLevies + request.LeviesDelta;

        if (newNetPremium <= 0m)
        {
            return (null, "حق بیمهٔ جدید باید مثبت باشد.");
        }

        if (newServiceFee < 0m || newLevies < 0m)
        {
            return (null, "کارمزد و عوارض جدید نمی‌توانند منفی باشند.");
        }

        // The VAT rate is the one that was in force on the POLICY's issue date, not today's: the rate
        // is locked at issuance (Policy.VatAmount), and an endorsement must not retroactively apply a
        // later budget law to the original fee.
        var vatRatePercent = await dbContext.VatRates.AsNoTracking()
            .Where(r => r.EffectiveFrom <= policy.IssueDate
                && (r.EffectiveTo == null || r.EffectiveTo >= policy.IssueDate))
            .OrderByDescending(r => r.EffectiveFrom)
            .Select(r => (decimal?)r.RatePercent)
            .FirstOrDefaultAsync(ct);

        var newVat = VatCalculator.Amount(newServiceFee, vatRatePercent);
        var newTotal = newNetPremium + newLevies + newServiceFee + newVat;

        if (newTotal <= 0m)
        {
            return (null, "مبلغ کل جدید بیمه‌نامه باید مثبت باشد.");
        }

        var downPaymentReceived = policy.DownPayment > 0 && await dbContext.Payments.AsNoTracking()
            .AnyAsync(p => p.InstallmentIdHint == policy.Id && p.Method == DownPaymentMethod && !p.IsDeleted, ct);

        // Money already in hand is a hard floor. Installment policies get the same guarantee from
        // EndorsementCalculator (each open installment >= its PaidAmount); a cash policy has no
        // schedule, so its receipts are summed here.
        if (!policy.IsInstallment)
        {
            var collected = await PolicyCollectedAsync(policy.Id, ct);

            if (newTotal < collected)
            {
                return (null, "مبلغ جدید نمی‌تواند کمتر از مبلغی باشد که قبلاً از مشتری دریافت شده است.");
            }
        }

        var warnings = new List<string>();
        var installmentChanges = new List<EndorsementInstallmentChangeDto>();

        if (policy.IsInstallment && request.AffectsInstallments && hasMoneyDelta)
        {
            var open = installments.Where(i => i.Status != InstallmentStatus.Settled).ToList();
            if (open.Count == 0)
            {
                return (null, EndorsementCalculator.NoOpenInstallmentsError);
            }

            var settledTotal = installments
                .Where(i => i.Status == InstallmentStatus.Settled)
                .Sum(i => i.Amount);
            var target = newTotal - policy.DownPayment - settledTotal;

            var (redistributed, redistributeError) = EndorsementCalculator.Redistribute(
                target, open.Select(i => i.PaidAmount).ToList());
            if (redistributeError is not null)
            {
                return (null, redistributeError);
            }

            for (var index = 0; index < open.Count; index++)
            {
                var installment = open[index];
                var before = installment.Amount;
                var after = redistributed![index];

                if (after == before)
                {
                    continue;
                }

                installment.Amount = after;
                installment.Status = installment.PaidAmount <= 0m
                    ? InstallmentStatus.Unpaid
                    : installment.PaidAmount >= after
                        ? InstallmentStatus.Settled
                        : InstallmentStatus.Partial;

                installmentChanges.Add(new EndorsementInstallmentChangeDto(
                    installment.Id, installment.SeqNo, before, after, installment.PaidAmount,
                    installment.Status.ToString()));
            }

            if (installmentChanges.Count > 0)
            {
                warnings.Add("بازمحاسبهٔ اقساط باز انجام شد؛ اقساط تسویه‌شده دست‌نخورده ماندند.");
            }
        }

        var commissionBefore = await EndorsementCommissionTotalsAsync(policy.Id, ct);
        var commissionAfter = commissionBefore;

        if (policy.IsInstallment && request.AffectsInstallments && hasMoneyDelta && installments.Count > 0)
        {
            var (marketerAfter, agencyAfter, commissionError) =
                await ReallocateEndorsementCommissionsAsync(
                    policy, installments, newNetPremium, newTotal, downPaymentReceived, ct);
            if (commissionError is not null)
            {
                return (null, commissionError);
            }

            commissionAfter = new EndorsementCommissionTotalsDto(
                marketerAfter, agencyAfter, ReleasedTotalOnTrackedSlices(policy.Id));
        }

        // A cash policy has no schedule for the reallocation above, so its single full-policy slice is
        // re-derived by the save path (SyncCashPolicyCommissionAsync). Show that same re-derivation
        // here: without it the form claimed a premium endorsement left the commission untouched while
        // the ledger changed on save. Paid/Forfeited slices are settled history and stay as they are.
        if (!policy.IsInstallment)
        {
            var fullPolicyEntry = await dbContext.AgencyCommissionEntries.AsNoTracking()
                .FirstOrDefaultAsync(c => c.PolicyId == policy.Id && c.IsFullPolicySlice, ct);
            var cashRate = policy.AgencyCommissionPercent ?? fullPolicyEntry?.RatePercent;

            if (cashRate is { } cashRatePercent
                && fullPolicyEntry is not { Status: CommissionStatus.Paid or CommissionStatus.Forfeited })
            {
                // The same three numbers the save path writes (SyncCashPolicyCommissionAsync): the
                // re-derived slice, and the part of it the money collected so far releases. Without
                // the second figure the form hid why a recorded commission was not yet payable.
                var collectedForRelease = await PolicyCollectedAsync(policy.Id, ct);
                var expectedAfter = CommissionRelease.Expected(newNetPremium, cashRatePercent);

                commissionAfter = new EndorsementCommissionTotalsDto(
                    commissionAfter.MarketerTotal,
                    expectedAfter,
                    CommissionRelease.Released(expectedAfter, newTotal, collectedForRelease));
            }
        }

        var endorsementNo = request.EndorsementNo?.Trim();
        if (string.IsNullOrEmpty(endorsementNo))
        {
            endorsementNo = await SuggestEndorsementNumberAsync(policy, ct);
        }

        if (endorsementNo.Length > EndorsementNoMaxLength)
        {
            return (null, $"شمارهٔ الحاقیه باید حداکثر {EndorsementNoMaxLength} کاراکتر باشد.");
        }

        var duplicate = await dbContext.Endorsements.AsNoTracking()
            .IgnoreQueryFilters()
            .AnyAsync(e => e.AgencyId == policy.AgencyId && e.EndorsementNo == endorsementNo, ct);
        if (duplicate)
        {
            return (null, "این شمارهٔ الحاقیه قبلاً ثبت شده است.");
        }

        policy.NetPremium = newNetPremium;
        policy.ServiceFee = newServiceFee;
        policy.Levies = newLevies;
        policy.VatAmount = newVat;

        if (policy.AgencyCommissionPercent is { } agencyRate)
        {
            policy.AgencyCommissionAmount = Math.Round(
                newNetPremium * agencyRate / 100m, 0, MidpointRounding.AwayFromZero);
        }

        var entity = new Endorsement
        {
            AgencyId = policy.AgencyId,
            PolicyId = policy.Id,
            EndorsementNo = endorsementNo,
            Type = type,
            IssueDate = request.IssueDate,
            PremiumDelta = request.PremiumDelta,
            ServiceFeeDelta = request.ServiceFeeDelta,
            LeviesDelta = request.LeviesDelta,
            // What this document makes the customer owe, including the VAT movement it causes —
            // the base of the endorsement receipt cap (stage A) and of the endorsement settlement
            // report. Computed here, once, from the same numbers the preview showed.
            CollectibleAmount = request.PremiumDelta + request.ServiceFeeDelta + request.LeviesDelta
                + (newVat - oldVat),
            AffectsInstallments = request.AffectsInstallments,
            Description = description,
        };

        var result = new EndorsementResultDto(
            Guid.Empty,
            endorsementNo,
            type,
            request.IssueDate,
            request.PremiumDelta,
            request.ServiceFeeDelta,
            request.LeviesDelta,
            description,
            new EndorsementPolicyMoneyDto(oldNetPremium, oldServiceFee, oldLevies, oldVat, oldTotal),
            new EndorsementPolicyMoneyDto(newNetPremium, newServiceFee, newLevies, newVat, newTotal),
            installmentChanges,
            commissionBefore,
            commissionAfter,
            warnings);

        return (new EndorsementPlan(entity, result), null);
    }

    private static string? ValidateEndorsementSign(string type, CreateEndorsementRequest request) => type switch
    {
        EndorsementTypes.PremiumIncrease when request.PremiumDelta <= 0m =>
            "برای «افزایش حق بیمه»، تغییر حق بیمه باید مثبت باشد.",
        EndorsementTypes.PremiumDecrease when request.PremiumDelta >= 0m =>
            "برای «کاهش حق بیمه»، تغییر حق بیمه باید منفی باشد.",
        EndorsementTypes.ServiceFeeIncrease when request.ServiceFeeDelta <= 0m =>
            "برای «افزایش کارمزد»، تغییر کارمزد باید مثبت باشد.",
        EndorsementTypes.ServiceFeeDecrease when request.ServiceFeeDelta >= 0m =>
            "برای «کاهش کارمزد»، تغییر کارمزد باید منفی باشد.",
        _ => null,
    };

    /// <summary>
    /// الحاقیه‌های پرداخت‌نشده — the feed behind the «اعلان‌ها» page. A cash policy has no
    /// installment to be overdue, so an endorsement that raised the total never appears in the
    /// overdue list; this endpoint is the only place the money it left behind is visible.
    ///
    /// Only cash policies: on an installment policy the endorsement's amount was folded into the
    /// schedule, and the unpaid part is already an open installment. Cancelled and soft-deleted rows
    /// are left out — nothing on them is collectible.
    /// </summary>
    [HttpGet("/api/endorsements/outstanding")]
    [Authorize(Policy = Permissions.PolicyRead)]
    public async Task<ActionResult<IReadOnlyList<UnpaidEndorsementDto>>> UnpaidEndorsements(
        CancellationToken ct)
    {
        var rows = await dbContext.Endorsements.AsNoTracking()
            .Where(e => !e.IsDeleted
                && e.CollectibleAmount > 0m
                && !e.Policy.IsInstallment
                && !e.Policy.IsDeleted
                && e.Policy.Status != PolicyStatus.Cancelled)
            .OrderBy(e => e.IssueDate)
            .ThenBy(e => e.EndorsementNo)
            .Take(UnpaidEndorsementLimit)
            .Select(e => new
            {
                e.Id,
                e.EndorsementNo,
                e.IssueDate,
                e.CollectibleAmount,
                PolicyId = e.PolicyId,
                e.Policy.PolicyNumber,
                CustomerFullName = e.Policy.Customer.FullName,
                PolicyTotal = e.Policy.TotalReceivable,
                CollectedOnDocument = dbContext.Payments
                    .Where(p => p.EndorsementId == e.Id && !p.IsDeleted
                        && p.Method != WellKnownPaymentMethods.CancellationRefund
                        && p.Method != WellKnownPaymentMethods.CancellationRefundReversal)
                    .Sum(p => (decimal?)p.Amount) ?? 0m,
                CollectedOnPolicy = dbContext.Payments
                    .Where(p => p.InstallmentIdHint == e.PolicyId && !p.IsDeleted
                        && p.Method != WellKnownPaymentMethods.CancellationRefund
                        && p.Method != WellKnownPaymentMethods.CancellationRefundReversal)
                    .Sum(p => (decimal?)p.Amount) ?? 0m,
            })
            .ToListAsync(ct);

        var dtos = rows
            .Select(r =>
            {
                var collectible = r.CollectibleAmount ?? 0m;
                var remaining = collectible - r.CollectedOnDocument;
                var policyOutstanding = r.PolicyTotal - r.CollectedOnPolicy;
                return new UnpaidEndorsementDto(
                    r.PolicyId, r.PolicyNumber, r.CustomerFullName,
                    r.Id, r.EndorsementNo, r.IssueDate,
                    collectible, r.CollectedOnDocument, Math.Max(0m, remaining),
                    Math.Max(0m, policyOutstanding));
            })
            .Where(d => d.Remaining > 0m)
            .ToList();

        return Ok(dtos);
    }

    /// <summary>Suggest `{policyNumber}/{n:00}` — the policy number plus a two-digit suffix, the
    /// document-numbering the agencies use on paper (`1110/576210/405/000001/01`). The suffix is
    /// padded so a text sort keeps `/09` before `/10`. Numbers written by the older `-A{n}` scheme
    /// are read too, so an existing endorsement can never be re-issued under a new number.
    /// IgnoreQueryFilters keeps a soft-deleted endorsement's number consumed.</summary>
    private async Task<string> SuggestEndorsementNumberAsync(Policy policy, CancellationToken ct)
    {
        var numbers = await dbContext.Endorsements.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(e => e.PolicyId == policy.Id)
            .Select(e => e.EndorsementNo)
            .ToListAsync(ct);

        var prefix = policy.PolicyNumber + "/";
        var next = 1;
        foreach (var number in numbers)
        {
            string? suffix = null;
            if (number.StartsWith(prefix, StringComparison.Ordinal))
            {
                suffix = number[prefix.Length..];
            }
            else
            {
                var marker = number.LastIndexOf("-A", StringComparison.Ordinal);
                if (marker >= 0)
                {
                    suffix = number[(marker + 2)..];
                }
            }

            if (suffix is not null && int.TryParse(suffix, out var parsed) && parsed >= next)
            {
                next = parsed + 1;
            }
        }

        return $"{policy.PolicyNumber}/{next:00}";
    }

    private async Task<EndorsementCommissionTotalsDto> EndorsementCommissionTotalsAsync(
        Guid policyId, CancellationToken ct)
    {
        var marketerTotal = await dbContext.CommissionEntries.AsNoTracking()
            .Where(c => c.PolicyId == policyId)
            .SumAsync(c => c.Amount, ct);
        // The full-policy slice counts too: on a cash policy it IS the agency's commission, and
        // leaving it out made the preview read 0 → 0 for every premium endorsement.
        var agencyTotal = await dbContext.AgencyCommissionEntries.AsNoTracking()
            .Where(c => c.PolicyId == policyId)
            .SumAsync(c => c.Amount, ct);
        var agencyReleasedTotal = await dbContext.AgencyCommissionEntries.AsNoTracking()
            .Where(c => c.PolicyId == policyId)
            .SumAsync(c => c.ReleasedAmount, ct);

        return new EndorsementCommissionTotalsDto(marketerTotal, agencyTotal, agencyReleasedTotal);
    }

    /// <summary>Released total of the slices currently tracked for the policy — used right after the
    /// reallocation, where a newly created Payable slice is not in the database yet.</summary>
    private decimal ReleasedTotalOnTrackedSlices(Guid policyId) =>
        dbContext.ChangeTracker.Entries<AgencyCommissionEntry>()
            .Where(e => e.State != EntityState.Deleted && e.Entity.PolicyId == policyId)
            .Sum(e => e.Entity.ReleasedAmount);

    /// <summary>
    /// Re-derives both ledgers from the NEW NetPremium and the CURRENT installment amounts. Paid and
    /// Payable slices are earned history and never shrink; their drift is absorbed by the last
    /// Pending slice so the guard (downShare + Σ instShare == totalCommission) still holds to the
    /// rial. Missing slices are created (an imported policy may have a marketer and rate but no
    /// ledger yet) — otherwise an endorsement would raise the base without ever paying commission
    /// on the increase.
    /// </summary>
    private async Task<(decimal MarketerAfter, decimal AgencyAfter, string? Error)>
        ReallocateEndorsementCommissionsAsync(
            Policy policy, IReadOnlyList<Installment> installments,
            decimal newNetPremium, decimal newTotal, bool downPaymentReceived, CancellationToken ct)
    {
        var amounts = installments.Select(i => (i.Id, i.Amount)).ToList();
        var settledIds = installments
            .Where(i => i.Status == InstallmentStatus.Settled)
            .Select(i => i.Id)
            .ToHashSet();
        var now = DateTimeOffset.UtcNow;

        var marketerEntries = await dbContext.CommissionEntries
            .Where(c => c.PolicyId == policy.Id)
            .ToListAsync(ct);

        var marketerAfter = marketerEntries.Sum(e => e.Amount);

        if (policy.MarketerId is { } marketerId && policy.MarketerRatePercent is { } marketerRate)
        {
            var slices = CommissionGenerator.Generate(
                newNetPremium, marketerRate, newTotal, policy.DownPayment, amounts);

            marketerAfter = slices.Sum(s => s.Amount);
            var error = ApplyMarketerSlices(
                slices, marketerEntries, policy, marketerId, marketerRate,
                downPaymentReceived, settledIds, now);
            if (error is not null)
            {
                return (marketerAfter, 0m, error);
            }
        }

        var agencyEntries = await dbContext.AgencyCommissionEntries
            .Where(c => c.PolicyId == policy.Id && !c.IsFullPolicySlice)
            .ToListAsync(ct);

        var agencyAfter = agencyEntries.Sum(e => e.Amount);

        if (policy.AgencyCommissionPercent is { } agencyRate)
        {
            var slices = CommissionGenerator.Generate(
                newNetPremium, agencyRate, newTotal, policy.DownPayment, amounts);

            agencyAfter = slices.Sum(s => s.Amount);
            var error = ApplyAgencySlices(
                slices, agencyEntries, policy, agencyRate,
                downPaymentReceived, settledIds, now);
            if (error is not null)
            {
                return (marketerAfter, agencyAfter, error);
            }
        }

        return (marketerAfter, agencyAfter, null);
    }

    private string? ApplyMarketerSlices(
        IReadOnlyList<CommissionSlice> slices, IReadOnlyList<CommissionEntry> entries,
        Policy policy, Guid marketerId, decimal ratePercent,
        bool downPaymentReceived, HashSet<Guid> settledIds, DateTimeOffset now)
    {
        var byInstallment = entries
            .Where(e => e.InstallmentId is not null)
            .ToDictionary(e => e.InstallmentId!.Value);
        var downEntry = entries.FirstOrDefault(e => e.InstallmentId is null);

        var frozenDrift = 0m;
        CommissionEntry? lastPending = null;

        foreach (var slice in slices)
        {
            var entry = slice.InstallmentId is { } installmentId
                ? byInstallment.GetValueOrDefault(installmentId)
                : downEntry;

            if (entry is null)
            {
                entry = new CommissionEntry
                {
                    AgencyId = policy.AgencyId,
                    MarketerId = marketerId,
                    PolicyId = policy.Id,
                    InstallmentId = slice.InstallmentId,
                    BasePortion = slice.BasePortion,
                    RatePercent = ratePercent,
                    Amount = slice.Amount,
                    Status = PayableFor(slice.InstallmentId, downPaymentReceived, settledIds),
                    EligibleAt = IsPayable(slice.InstallmentId, downPaymentReceived, settledIds) ? now : null,
                };
                dbContext.CommissionEntries.Add(entry);

                if (slice.InstallmentId is { } createdId)
                {
                    byInstallment[createdId] = entry;
                }
                else
                {
                    downEntry = entry;
                }

                lastPending = entry;
                continue;
            }

            if (entry.Status != CommissionStatus.Pending)
            {
                frozenDrift += slice.Amount - entry.Amount;
                continue;
            }

            entry.BasePortion = slice.BasePortion;
            entry.Amount = slice.Amount;
            lastPending = entry;
        }

        if (frozenDrift != 0m)
        {
            if (lastPending is null)
            {
                return FrozenSlicesError;
            }

            var adjusted = lastPending.Amount + frozenDrift;
            if (adjusted < 0m)
            {
                return PaidCommissionTooHighError;
            }

            lastPending.Amount = adjusted;
        }

        return null;
    }

    private string? ApplyAgencySlices(
        IReadOnlyList<CommissionSlice> slices, IReadOnlyList<AgencyCommissionEntry> entries,
        Policy policy, decimal ratePercent,
        bool downPaymentReceived, HashSet<Guid> settledIds, DateTimeOffset now)
    {
        var byInstallment = entries
            .Where(e => e.InstallmentId is not null)
            .ToDictionary(e => e.InstallmentId!.Value);
        var downEntry = entries.FirstOrDefault(e => e.InstallmentId is null);

        var frozenDrift = 0m;
        AgencyCommissionEntry? lastPending = null;

        foreach (var slice in slices)
        {
            var entry = slice.InstallmentId is { } installmentId
                ? byInstallment.GetValueOrDefault(installmentId)
                : downEntry;

            if (entry is null)
            {
                var isPayable = IsPayable(slice.InstallmentId, downPaymentReceived, settledIds);
                entry = new AgencyCommissionEntry
                {
                    AgencyId = policy.AgencyId,
                    PolicyId = policy.Id,
                    InstallmentId = slice.InstallmentId,
                    IsFullPolicySlice = false,
                    BasePortion = slice.BasePortion,
                    RatePercent = ratePercent,
                    Amount = slice.Amount,
                    Status = PayableFor(slice.InstallmentId, downPaymentReceived, settledIds),
                    // A slice created for an already-settled installment is earned in full; leaving
                    // ReleasedAmount at 0 made "recorded" and "payable" disagree for ever.
                    ReleasedAmount = isPayable ? slice.Amount : 0m,
                    EligibleAt = isPayable ? now : null,
                };
                dbContext.AgencyCommissionEntries.Add(entry);

                if (slice.InstallmentId is { } createdId)
                {
                    byInstallment[createdId] = entry;
                }
                else
                {
                    downEntry = entry;
                }

                lastPending = entry;
                continue;
            }

            if (entry.Status != CommissionStatus.Pending)
            {
                frozenDrift += slice.Amount - entry.Amount;
                continue;
            }

            entry.BasePortion = slice.BasePortion;
            entry.Amount = slice.Amount;
            lastPending = entry;
        }

        if (frozenDrift != 0m)
        {
            if (lastPending is null)
            {
                return FrozenSlicesError;
            }

            var adjusted = lastPending.Amount + frozenDrift;
            if (adjusted < 0m)
            {
                return PaidCommissionTooHighError;
            }

            lastPending.Amount = adjusted;
        }

        return null;
    }

    private static CommissionStatus PayableFor(
        Guid? installmentId, bool downPaymentReceived, HashSet<Guid> settledIds) =>
        IsPayable(installmentId, downPaymentReceived, settledIds)
            ? CommissionStatus.Payable
            : CommissionStatus.Pending;

    private static bool IsPayable(
        Guid? installmentId, bool downPaymentReceived, HashSet<Guid> settledIds) =>
        installmentId is null
            ? downPaymentReceived
            : settledIds.Contains(installmentId.Value);
}

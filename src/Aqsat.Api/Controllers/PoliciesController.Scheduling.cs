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

/// <summary>Installment schedule generation (single and batch) and down-payment receipt. Part of <see cref="PoliciesController"/>; routes, DI and attributes live on the main declaration.</summary>
public sealed partial class PoliciesController
{
    /// <summary>Imported policies flagged installment but not yet scheduled — the batch grid's
    /// worklist. InstallmentCount == 0 is the "not yet scheduled" marker Task 6/7's import commit
    /// leaves behind.</summary>
    [HttpGet("pending-schedule")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<IReadOnlyList<PendingSchedulePolicyDto>>> PendingSchedule(CancellationToken ct)
    {
        var policies = await dbContext.Policies
            .AsNoTracking()
            .Where(p => p.IsInstallment && p.InstallmentCount == 0)
            .Include(p => p.Customer)
            .OrderBy(p => p.PolicyNumber)
            // TotalReceivable is [NotMapped], so its parts are summed explicitly here — the
            // levies belong on the amount still to be scheduled (Policy.Levies).
            .Select(p => new PendingSchedulePolicyDto(p.Id, p.PolicyNumber, p.Customer.FullName, p.ContractName, p.NetPremium + p.Levies + p.ServiceFee))
            .ToListAsync(ct);

        return Ok(policies);
    }

    [HttpGet("{id:guid}/suggest-down-payment")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<decimal>> SuggestDownPayment(Guid id, [FromQuery] int installmentCount, CancellationToken ct)
    {
        if (installmentCount <= 0)
        {
            return ValidationProblem("تعداد اقساط باید مثبت باشد.");
        }

        var policy = await dbContext.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        return Ok(DownPaymentSuggester.Suggest(policy.TotalReceivable, installmentCount));
    }

    [HttpPost("{id:guid}/schedule")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<ScheduleResultDto>> Schedule(Guid id, ScheduleRequest request, CancellationToken ct)
    {
        var (result, error) = await GenerateScheduleAsync(id, request.DownPayment, request.InstallmentCount, request.DownPaymentDueDate, ct);
        return error is not null ? ValidationProblem(error) : Ok(result);
    }

    [HttpPost("schedule-batch")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<IReadOnlyList<BatchScheduleResultDto>>> ScheduleBatch(
        IReadOnlyList<BatchScheduleItem> items, CancellationToken ct)
    {
        var results = new List<BatchScheduleResultDto>();
        foreach (var item in items)
        {
            var (result, error) = await GenerateScheduleAsync(item.PolicyId, item.DownPayment, item.InstallmentCount, downPaymentDueDate: null, ct);
            results.Add(new BatchScheduleResultDto(item.PolicyId, result, error));
        }

        return Ok(results);
    }

    /// <summary>Stage 4/7 — the actual money-in-hand event for a scheduled policy's down payment,
    /// decoupled from /schedule itself (which only sizes the installments). Flips the down-payment
    /// slice of both CommissionEntry (marketer) and AgencyCommissionEntry Payable, mirroring
    /// RecordPaymentAsync's per-installment flip. Idempotent the same way (rule 24):
    /// InstallmentIdHint = policy.Id, unique per (AgencyId, PaidOn, Amount).</summary>
    [HttpPost("{id:guid}/receive-down-payment")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    [Authorize(Policy = Permissions.PaymentWrite)]
    public async Task<ActionResult<ReceiveDownPaymentResultDto>> ReceiveDownPayment(
        Guid id, ReceiveDownPaymentRequest request, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null)
        {
            return NotFound();
        }

        if (policy.Status is not (PolicyStatus.Active or PolicyStatus.PendingConfirmation))
        {
            return ValidationProblem("برای بیمه‌نامهٔ لغوشده یا نهایی‌نشده نمی‌توان پرداخت ثبت کرد.");
        }

        if (policy.InstallmentCount == 0)
        {
            return ValidationProblem("این بیمه‌نامه هنوز زمان‌بندی نشده است.");
        }

        // انسداد کامل (owner decision 2026-09-01) — a wizard-issued installment policy's down
        // payment cannot be recorded, manually or otherwise, until the portal verification chain
        // (fee paid → credit report → agency approval → customer contract approval) is done. The
        // online portal path satisfies this by construction: PayDownPaymentAsync only runs at
        // stage CustomerApproved. The owner's live switch releases the block (2026-10-06): with
        // verification off, a policy stuck mid-chain receipts exactly like a cash issuance.
        if (await VerificationGateActiveAsync(policy, ct))
        {
            var chainDone = await dbContext.CustomerPortalInvitations.AsNoTracking()
                .AnyAsync(i => i.PolicyId == policy.Id
                    && (i.Stage == PolicyVerificationStage.CustomerApproved || i.Stage == PolicyVerificationStage.Completed)
                    && !i.IsDeleted, ct);
            if (!chainDone)
            {
                return ValidationProblem(
                    "دریافت پیش‌پرداخت این بیمه‌نامهٔ اقساطی قبل از تکمیل اعتبارسنجی مشتری (پرداخت کارمزد، استعلام اعتباری، تأیید نمایندگی و تأیید قرارداد توسط مشتری) امکان‌پذیر نیست.");
            }
        }

        // Risk issuance gate for down payment — refuse if the customer's latest risk decision
        // is Decline and the agency gate is HardBlock or SoftBlock.
        var downGate = await issuanceGate.EvaluateAsync(policy.CustomerId, policy.AgencyId, ct);
        if (downGate.IsBlocked)
        {
            return ValidationProblem(downGate.Reason);
        }

        if (policy.DownPayment <= 0)
        {
            return ValidationProblem("این بیمه‌نامه پیش‌پرداختی ندارد.");
        }

        if (!PaymentDateValidator.IsValid(request.PaidOn))
        {
            return ValidationProblem(PaymentDateValidator.ErrorMessage);
        }

        var downMethodType = request.MethodType ?? PaymentMethod.Cash;
        var downMethodLabel = downMethodType switch
        {
            PaymentMethod.Cash => "نقدی",
            PaymentMethod.BankTransfer => "واریز بانکی",
            PaymentMethod.Cheque => "چک",
            PaymentMethod.PosDirect => "پوز مستقیم بیمه‌گر",
            _ => null,
        };
        var downCashBoxId = downMethodType == PaymentMethod.Cheque && request.Cheque is not null
            ? request.Cheque.CashBoxId
            : request.CashBoxId;
        if (downMethodType == PaymentMethod.Cash && downCashBoxId is null)
        {
            var boxes = await dbContext.CashBoxes.AsNoTracking().Where(c => c.IsActive)
                .OrderBy(c => c.Id).Select(c => (Guid?)c.Id).Take(2).ToListAsync(ct);
            if (boxes.Count != 1)
                return ValidationProblem(boxes.Count == 0
                    ? "برای پرداخت نقدی صندوق فعال انتخاب کنید."
                    : "چند صندوق فعال وجود دارد؛ صندوق پرداخت را انتخاب کنید.");
            downCashBoxId = boxes[0];
        }
        var shapeError = OperatorPaymentValidator.Validate(
            downMethodLabel ?? string.Empty, downMethodType,
            downCashBoxId, request.BankAccountId, request.Cheque);
        if (shapeError is not null)
        {
            return ValidationProblem(shapeError);
        }
        if (downMethodType == PaymentMethod.Cash && await CashBoxExistsAsync(downCashBoxId!.Value, ct) is { } cashBoxError)
        {
            return ValidationProblem(cashBoxError);
        }
        if (downMethodType == PaymentMethod.BankTransfer && await BankAccountExistsAsync(request.BankAccountId!.Value, ct) is { } bankError)
        {
            return ValidationProblem(bankError);
        }

        // A policy has one down-payment event, not one per date. The old date+amount dedupe key
        // allowed a second receipt on another date and corrupted cash/commission reports.
        // Serialize the one-down-payment-per-policy check with the insert; the existing composite
        // unique index (hint,date,amount) cannot catch a concurrent request using another date.
        await using var paymentTx = await dbContext.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);
        var existing = await dbContext.Payments.AsNoTracking().FirstOrDefaultAsync(
            p => p.InstallmentIdHint == policy.Id && p.Method == DownPaymentMethod && !p.IsDeleted, ct);
        if (existing is not null)
        {
            return Ok(new ReceiveDownPaymentResultDto(existing.Id, existing.Amount));
        }

        var occurredAt = DateTimeOffset.UtcNow;
        var payment = new Payment
        {
            AgencyId = policy.AgencyId,
            CustomerId = policy.CustomerId,
            InstallmentIdHint = policy.Id,
            Amount = policy.DownPayment,
            PaidOn = request.PaidOn,
            Method = DownPaymentMethod,
            ReferenceNo = request.ReferenceNo,
            MethodType = downMethodType,
            CashBoxId = downCashBoxId,
            BankAccountId = request.BankAccountId,
            RecordedByUserId = currentUser.UserId,
        };

        if (payment.MethodType == PaymentMethod.Cheque)
        {
            if (request.Cheque is null)
            {
                return ValidationProblem("برای پیش‌پرداخت چکی، مشخصات چک الزامی است.");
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
            Description = $"ثبت پیش‌پرداخت بیمه‌نامهٔ {policy.PolicyNumber}",
            OccurredAt = occurredAt,
            IpAddress = CurrentRequestContext.IpAddress,
        });

        var downCommissionEntry = await dbContext.CommissionEntries
            .FirstOrDefaultAsync(c => c.PolicyId == policy.Id && c.InstallmentId == null, ct);
        if (downCommissionEntry is { Status: CommissionStatus.Pending })
        {
            downCommissionEntry.Status = CommissionStatus.Payable;
            downCommissionEntry.EligibleAt = occurredAt;
        }

        var downAgencyEntry = await dbContext.AgencyCommissionEntries
            .FirstOrDefaultAsync(c => c.PolicyId == policy.Id && c.InstallmentId == null && !c.IsFullPolicySlice, ct);
        if (downAgencyEntry is { Status: CommissionStatus.Pending })
        {
            downAgencyEntry.Status = CommissionStatus.Payable;
            downAgencyEntry.EligibleAt = occurredAt;
            downAgencyEntry.ReleasedAmount = downAgencyEntry.Amount;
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
                p => p.InstallmentIdHint == policy.Id && p.PaidOn == request.PaidOn && p.Amount == policy.DownPayment, ct);
            if (raced is not null)
            {
                return Ok(new ReceiveDownPaymentResultDto(raced.Id, raced.Amount));
            }

            return ValidationProblem("خطای پایگاه‌داده هنگام ثبت پیش‌پرداخت.");
        }

        await paymentTx.CommitAsync(ct);
        return Ok(new ReceiveDownPaymentResultDto(payment.Id, payment.Amount));
    }

    /// <summary>Dry-run for the issuance wizard's step 3 (owner decision 2026-12-13): the operator
    /// sees the exact installments before ANY policy row exists. Same validation and same math as
    /// POST /{id}/schedule — and deliberately not a single write.</summary>
    [HttpPost("schedule-preview")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public async Task<ActionResult<SchedulePreviewDto>> SchedulePreview(SchedulePreviewRequest request, CancellationToken ct)
    {
        var totalReceivable = request.NetPremium + request.Levies + request.ServiceFee;
        if (totalReceivable <= 0)
        {
            return ValidationProblem("مبلغ کل باید مثبت باشد.");
        }

        var (plan, error) = await PlanScheduleAsync(
            currentUser.ActiveOrganizationId, totalReceivable, request.StartDate, request.EndDate,
            request.DownPayment, request.InstallmentCount, ct);
        if (error is not null)
        {
            return ValidationProblem(error);
        }

        return Ok(new SchedulePreviewDto(
            plan!.ExceedsMaxInstallments,
            totalReceivable,
            request.DownPayment,
            plan.Rows.Sum(r => r.Amount),
            plan.Rows.Select(r => new InstallmentDto(r.SeqNo, r.DueDate, r.Amount)).ToList()));
    }

    /// <summary>Same DownPaymentSuggester as /{id}/suggest-down-payment, but for a policy the wizard
    /// has NOT created yet — the numbers come straight from the form.</summary>
    [HttpGet("schedule-suggest-down-payment")]
    [Authorize(Policy = Permissions.PolicyWrite)]
    public ActionResult<decimal> SuggestDownPaymentPreview([FromQuery] decimal totalReceivable, [FromQuery] int installmentCount)
    {
        if (installmentCount <= 0)
        {
            return ValidationProblem("تعداد اقساط باید مثبت باشد.");
        }

        if (totalReceivable <= 0)
        {
            return ValidationProblem("مبلغ کل باید مثبت باشد.");
        }

        return Ok(DownPaymentSuggester.Suggest(totalReceivable, installmentCount));
    }

    private sealed record SchedulePlanRow(int SeqNo, DateOnly DueDate, DateOnly SettlementDeadline, decimal Amount);

    private sealed record SchedulePlan(IReadOnlyList<SchedulePlanRow> Rows, bool ExceedsMaxInstallments);

    /// <summary>Validation, due dates and amounts without a single write. Shared by the wizard's
    /// preview, the atomic issuance (POST /policies carrying InstallmentCount) and /{id}/schedule, so
    /// the three can never disagree about a due date or a rounding remainder.</summary>
    private async Task<(SchedulePlan? Plan, string? Error)> PlanScheduleAsync(
        Guid agencyId, decimal totalReceivable, DateOnly startDate, DateOnly endDate,
        decimal downPayment, int installmentCount, CancellationToken ct)
    {
        if (installmentCount <= 0 || installmentCount > 120)
        {
            return (null, "تعداد اقساط باید بین ۱ و ۱۲۰ باشد.");
        }

        if (downPayment < 0 || downPayment >= totalReceivable)
        {
            return (null, "پیش‌پرداخت نامعتبر است.");
        }

        if (endDate < DueDateCalculator.CalculateDueDate(startDate, installmentCount))
        {
            return (null, "تاریخ سررسید آخرین قسط نمی‌تواند بعد از تاریخ پایان بیمه‌نامه باشد.");
        }

        var orgSettings = await dbContext.OrgSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.OrganizationId == agencyId, ct);
        // OrgSettings may not exist yet for every agency — the entity's own defaults (rule: never
        // hard-coded constants in business logic) apply when it doesn't.
        var maxInstallments = orgSettings?.MaxInstallments ?? 9;
        var shiftOnHoliday = orgSettings?.ShiftOnHoliday ?? true;
        var deadlineDays = orgSettings?.SettlementDeadlineDays ?? 3;

        var amounts = InstallmentAmountCalculator.CalculateAmounts(totalReceivable, downPayment, installmentCount);

        var rows = new List<SchedulePlanRow>(installmentCount);
        for (var seq = 1; seq <= installmentCount; seq++)
        {
            var dueDate = DueDateCalculator.CalculateDueDate(startDate, seq);
            var deadline = await DueDateCalculator.CalculateSettlementDeadlineAsync(dueDate, deadlineDays, shiftOnHoliday, holidayChecker, ct);
            rows.Add(new SchedulePlanRow(seq, dueDate, deadline, amounts[seq - 1]));
        }

        return (new SchedulePlan(rows, installmentCount > maxInstallments), null);
    }

    /// <summary>Writes a planned schedule: the installment rows plus both commission ledgers, exactly
    /// as /{id}/schedule always did. The caller owns the surrounding transaction.</summary>
    private async Task<ScheduleResultDto> ApplyScheduleAsync(
        Policy policy, SchedulePlan plan, decimal downPayment, DateOnly? downPaymentDueDate, CancellationToken ct)
    {
        var installments = new List<Installment>(plan.Rows.Count);
        foreach (var row in plan.Rows)
        {
            installments.Add(new Installment
            {
                AgencyId = policy.AgencyId,
                PolicyId = policy.Id,
                SeqNo = row.SeqNo,
                DueDate = row.DueDate,
                SettlementDeadline = row.SettlementDeadline,
                Amount = row.Amount,
                Status = InstallmentStatus.Unpaid,
            });
        }

        dbContext.Installments.AddRange(installments);
        policy.DownPayment = downPayment;
        policy.InstallmentCount = plan.Rows.Count;
        policy.DownPaymentDueDate = downPaymentDueDate;

        await dbContext.SaveChangesAsync(ct);

        if (policy.MarketerId is { } marketerId && policy.MarketerRatePercent is { } ratePercent)
        {
            var slices = CommissionGenerator.Generate(
                policy.NetPremium, ratePercent, policy.TotalReceivable, downPayment,
                installments.Select(i => (i.Id, i.Amount)).ToList());

            foreach (var slice in slices)
            {
                dbContext.CommissionEntries.Add(new CommissionEntry
                {
                    AgencyId = policy.AgencyId,
                    MarketerId = marketerId,
                    PolicyId = policy.Id,
                    InstallmentId = slice.InstallmentId,
                    BasePortion = slice.BasePortion,
                    RatePercent = ratePercent,
                    Amount = slice.Amount,
                    Status = CommissionStatus.Pending,
                });
            }

            await dbContext.SaveChangesAsync(ct);
        }

        // Mirrors the marketer commission generation immediately above, minus the MarketerId
        // dimension — same CommissionGenerator, same rounding/proportional-slice guarantee, only
        // runs when a rate was actually locked at issuance (stage 2/7).
        if (policy.AgencyCommissionPercent is { } agencyRatePercent)
        {
            var agencySlices = CommissionGenerator.Generate(
                policy.NetPremium, agencyRatePercent, policy.TotalReceivable, downPayment,
                installments.Select(i => (i.Id, i.Amount)).ToList());

            foreach (var slice in agencySlices)
            {
                dbContext.AgencyCommissionEntries.Add(new AgencyCommissionEntry
                {
                    AgencyId = policy.AgencyId,
                    PolicyId = policy.Id,
                    InstallmentId = slice.InstallmentId,
                    IsFullPolicySlice = false,
                    BasePortion = slice.BasePortion,
                    RatePercent = agencyRatePercent,
                    Amount = slice.Amount,
                    Status = CommissionStatus.Pending,
                });
            }

            await dbContext.SaveChangesAsync(ct);
        }

        return new ScheduleResultDto(
            policy.Id,
            plan.ExceedsMaxInstallments,
            installments.Select(i => new InstallmentDto(i.SeqNo, i.DueDate, i.Amount)).ToList());
    }

    private async Task<(ScheduleResultDto? Result, string? Error)> GenerateScheduleAsync(
        Guid policyId, decimal downPayment, int installmentCount, DateOnly? downPaymentDueDate, CancellationToken ct)
    {
        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == policyId, ct);
        if (policy is null)
        {
            return (null, "بیمه‌نامه یافت نشد.");
        }

        // Schedule rows and both commission ledgers form one financial unit of work. A partial
        // save used to leave a scheduled policy with no commission (and no way to retry, because
        // InstallmentCount was already set), so the database transaction is now the boundary.
        await using var tx = await dbContext.Database.BeginTransactionAsync(ct);

        if (policy.InstallmentCount > 0)
        {
            return (null, "این بیمه‌نامه قبلاً زمان‌بندی شده است.");
        }

        if (!policy.IsInstallment)
        {
            return (null, "بیمه‌نامه نقدی اقساط ندارد و قابل زمان‌بندی نیست.");
        }

        if (policy.Status is not (PolicyStatus.Active or PolicyStatus.PendingConfirmation))
        {
            return (null, "بیمه‌نامه لغوشده یا نهایی‌نشده قابل زمان‌بندی نیست.");
        }

        var (plan, error) = await PlanScheduleAsync(
            policy.AgencyId, policy.TotalReceivable, policy.StartDate, policy.EndDate,
            downPayment, installmentCount, ct);
        if (error is not null)
        {
            return (null, error);
        }

        var schedule = await ApplyScheduleAsync(policy, plan!, downPayment, downPaymentDueDate, ct);

        await tx.CommitAsync(ct);
        return (schedule, null);
    }
}

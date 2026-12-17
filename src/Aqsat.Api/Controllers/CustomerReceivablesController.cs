using System.Data;
using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Aqsat.Api.Controllers;

/// <summary>
/// «تسویهٔ مطالبه از مشتری» — the receipt endpoint for the debt a cancellation leaves behind.
/// The claim's own remaining balance (Amount − PaidAmount) is the cap, receipts are idempotent
/// (rule 24, same ClientRequestId as every other receipt path), and the write is serialized per
/// receivable so two concurrent receipts can never overshoot the balance. A receipt is a real
/// Payment against the customer, so it flows into the cash-flow balances and the customer's payment
/// history like any other collection.
/// </summary>
[ApiController]
[Route("api/receivables")]
[Authorize(Policy = Permissions.PaymentWrite)]
public sealed class CustomerReceivablesController(AppDbContext dbContext, ICurrentUserContext currentUser) : ControllerBase
{
    [HttpPost("{id:guid}/settle")]
    public async Task<ActionResult<ReceivableSettlementResultDto>> Settle(
        Guid id, SettleReceivableRequest request, CancellationToken ct)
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

        // Money for a receivable belongs to the agency — PosDirect routes to the insurer's account
        // and Online is a portal-only path, so neither can settle an agency claim.
        if (request.MethodType is PaymentMethod.PosDirect or PaymentMethod.Online)
        {
            return ValidationProblem("برای تسویهٔ مطالبه فقط نقدی، واریز بانکی یا چک مجاز است.");
        }

        var methodType = request.MethodType ?? PaymentMethod.Cash;
        var cashBoxId = methodType == PaymentMethod.Cheque && request.Cheque is not null
            ? request.Cheque.CashBoxId
            : request.CashBoxId;
        if (methodType == PaymentMethod.Cash && cashBoxId is null)
        {
            var boxes = await dbContext.CashBoxes.AsNoTracking()
                .Where(c => c.IsActive).OrderBy(c => c.Id).Select(c => (Guid?)c.Id).Take(2).ToListAsync(ct);
            if (boxes.Count != 1)
            {
                return ValidationProblem(boxes.Count == 0
                    ? "برای دریافت نقدی صندوق فعال انتخاب کنید."
                    : "چند صندوق فعال وجود دارد؛ صندوق دریافت را انتخاب کنید.");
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

        // Serialize receipt attempts per receivable: two operators hitting "ثبت" together must
        // wait for each other, and the second always sees the first one's balance (rule 21/24).
        await using var tx = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

        // Idempotency pre-check (rule 24): a retried submission returns the original receipt's
        // numbers rather than a second receipt.
        if (request.ClientRequestId is { } clientRequestId)
        {
            var existing = await dbContext.Payments.AsNoTracking()
                .FirstOrDefaultAsync(p => p.ClientRequestId == clientRequestId && !p.IsDeleted, ct);
            if (existing is not null)
            {
                if (existing.CustomerReceivableId != id)
                {
                    return ValidationProblem("این شناسهٔ درخواست قبلاً برای دریافت دیگری استفاده شده است.");
                }

                var existingReceivable = await dbContext.CustomerReceivables.AsNoTracking()
                    .SingleOrDefaultAsync(r => r.Id == id, ct);
                if (existingReceivable is null)
                {
                    return NotFound();
                }

                return Ok(ToResult(existing.Id, existingReceivable));
            }
        }

        var receivable = await dbContext.CustomerReceivables
            .Include(r => r.Policy)
            .FirstOrDefaultAsync(r => r.Id == id, ct);
        if (receivable is null)
        {
            return NotFound();
        }

        if (receivable.Status == CustomerReceivableStatus.Cancelled)
        {
            return ValidationProblem("این مطالبه به‌دلیل برگشت از ابطال لغو شده است.");
        }

        if (receivable.Remaining <= 0m)
        {
            return ValidationProblem("این مطالبه قبلاً تسویه شده است.");
        }

        if (request.Amount > receivable.Remaining)
        {
            return ValidationProblem("مبلغ دریافت از ماندهٔ مطالبه بیشتر است.");
        }

        var occurredAt = DateTimeOffset.UtcNow;
        var payment = new Payment
        {
            AgencyId = receivable.AgencyId,
            CustomerId = receivable.CustomerId,
            InstallmentIdHint = receivable.Id,
            CustomerReceivableId = receivable.Id,
            ClientRequestId = request.ClientRequestId,
            Amount = request.Amount,
            PaidOn = request.PaidOn,
            Method = request.Method,
            ReferenceNo = request.ReferenceNo,
            MethodType = methodType,
            CashBoxId = cashBoxId,
            BankAccountId = request.BankAccountId,
            RecordedByUserId = currentUser.UserId,
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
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
                AgencyId = receivable.AgencyId,
                Payment = payment,
                PolicyId = receivable.PolicyId,
                ChequeNumber = request.Cheque.ChequeNumber.Trim(),
                BankName = request.Cheque.BankName.Trim(),
                DueDate = request.Cheque.DueDate,
                PresenterName = request.Cheque.PresenterName.Trim(),
                CashBoxId = request.Cheque.CashBoxId,
                Status = CollateralStatus.Held,
            });
        }

        dbContext.Payments.Add(payment);

        receivable.PaidAmount += request.Amount;
        if (receivable.Remaining <= 0m)
        {
            receivable.Status = CustomerReceivableStatus.Settled;
            receivable.SettledOn = request.PaidOn;
        }
        else
        {
            receivable.Status = CustomerReceivableStatus.PartiallyPaid;
        }

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = receivable.AgencyId,
            UserId = currentUser.UserId,
            UserDisplayName = currentUser.DisplayName,
            EntityType = nameof(Payment),
            EntityId = payment.Id,
            PolicyId = receivable.PolicyId,
            Action = AuditAction.PaymentRecorded,
            Description = $"دریافت بابت تسویهٔ مطالبهٔ بیمه‌نامهٔ {receivable.Policy.PolicyNumber}: {request.Amount:#,0} تومان",
            OccurredAt = occurredAt,
            IpAddress = CurrentRequestContext.IpAddress,
        });

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            DetachPendingChanges(dbContext.ChangeTracker);

            var raced = request.ClientRequestId is { } racedId
                ? await dbContext.Payments.AsNoTracking()
                    .FirstOrDefaultAsync(p => p.ClientRequestId == racedId && !p.IsDeleted, ct)
                : null;
            if (raced is not null && raced.CustomerReceivableId == id)
            {
                var racedReceivable = await dbContext.CustomerReceivables.AsNoTracking()
                    .SingleOrDefaultAsync(r => r.Id == id, ct);
                if (racedReceivable is not null)
                {
                    return Ok(ToResult(raced.Id, racedReceivable));
                }
            }

            return ValidationProblem("خطای پایگاه‌داده هنگام ثبت دریافت. اگر پیام تکرار شد، دوباره تلاش کنید.");
        }

        await tx.CommitAsync(ct);

        return Ok(ToResult(payment.Id, receivable));
    }

    private static ReceivableSettlementResultDto ToResult(Guid paymentId, CustomerReceivable receivable) =>
        new(paymentId, receivable.Id, receivable.Amount, receivable.PaidAmount, receivable.Remaining,
            receivable.Status.ToString());

    private static void DetachPendingChanges(ChangeTracker changeTracker)
    {
        foreach (var entry in changeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    /// <summary>CLAUDE.md rule 11 — a referenced box/account must sit inside the caller's agency.
    /// RLS scopes the lookup; an invisible box reads as "not found", never as an FK violation.</summary>
    private async Task<string?> CashBoxExistsAsync(Guid cashBoxId, CancellationToken ct) =>
        await dbContext.CashBoxes.AsNoTracking().AnyAsync(c => c.Id == cashBoxId && c.IsActive, ct)
            ? null
            : "صندوق فعال انتخاب‌شده یافت نشد.";

    private async Task<string?> BankAccountExistsAsync(Guid bankAccountId, CancellationToken ct) =>
        await dbContext.BankAccounts.AsNoTracking().AnyAsync(a => a.Id == bankAccountId && a.IsActive, ct)
            ? null
            : "حساب بانکی فعال انتخاب‌شده یافت نشد.";
}

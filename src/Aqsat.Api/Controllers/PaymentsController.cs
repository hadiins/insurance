using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Application.Payments;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Payments;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Risk;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Aqsat.Api.Controllers;

/// <summary>
/// docs/TASKS.md Task 10 — payment recording + allocation per docs/PHASE-1-SPEC.md §3.4. A payment
/// is its own entity (CLAUDE.md rule 20); allocation defaults to oldest-due-date-first across the
/// customer's unsettled installments and can be overridden by the agent. Idempotency (rule 24) is
/// enforced twice: a pre-check for the common sequential case, and a unique-index catch for the
/// concurrent race — same defence-in-depth pattern Task 6's ImportService uses for duplicate rows.
/// </summary>
[ApiController]
[Route("api/payments")]
[Authorize(Policy = Permissions.PaymentWrite)]
public sealed class PaymentsController(
    AppDbContext dbContext, ICurrentUserContext currentUser, PaymentReversalService reversalService,
    RiskAssessmentTrigger riskTrigger) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<PaymentResultDto>> Record(RecordPaymentRequest request, CancellationToken ct)
    {
        var (result, error) = await RecordPaymentAsync(request, ct);
        return error is not null ? ValidationProblem(error) : Ok(result);
    }

    [HttpPost("batch")]
    public async Task<ActionResult<IReadOnlyList<BatchPaymentResultItem>>> Batch(
        IReadOnlyList<RecordPaymentRequest> items, CancellationToken ct)
    {
        // One SaveChanges per item — an unbounded array would hold a request thread (and its DB
        // connection) for as long as it takes to record thousands of payments.
        if (items.Count is 0 or > 200)
        {
            return ValidationProblem("هر درخواست دسته‌ای باید بین ۱ تا ۲۰۰ پرداخت داشته باشد.");
        }

        var results = new List<BatchPaymentResultItem>();
        foreach (var item in items)
        {
            var (result, error) = await RecordPaymentAsync(item, ct);
            results.Add(new BatchPaymentResultItem(item.InstallmentIdHint, result, error));
        }

        return Ok(results);
    }

    [HttpPost("{id:guid}/reverse")]
    public async Task<ActionResult> Reverse(Guid id, CancellationToken ct)
    {
        var customerId = await dbContext.Payments.AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => (Guid?)p.CustomerId)
            .FirstOrDefaultAsync(ct);

        var found = await reversalService.ReverseAsync(id, currentUser.UserId, currentUser.DisplayName, ct);
        if (!found)
        {
            return NotFound();
        }

        await dbContext.SaveChangesAsync(ct);

        // Reversing re-opens installments, so the debt picture changed right now.
        if (customerId is { } reversedCustomerId)
        {
            await riskTrigger.TryAssessAsync(
                reversedCustomerId, currentUser.UserId, currentUser.DisplayName, "برگشت پرداخت", ct);
        }

        return NoContent();
    }

    private async Task<(PaymentResultDto? Result, string? Error)> RecordPaymentAsync(RecordPaymentRequest request, CancellationToken ct)
    {
        if (request.Amount <= 0)
        {
            return (null, "مبلغ پرداخت باید مثبت باشد.");
        }

        if (!PaymentDateValidator.IsValid(request.PaidOn))
        {
            return (null, PaymentDateValidator.ErrorMessage);
        }

        // B16 — Method is free text that reports group on; only the four labels the receipt form
        // pairs with a PaymentMethod choice are acceptable from a client.
        if (!WellKnownPaymentMethods.OperatorMethodLabels.Contains(request.Method))
        {
            return (null, "روش پرداخت نامعتبر است.");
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
                return (null, boxes.Count == 0
                    ? "برای پرداخت نقدی صندوق فعال انتخاب کنید."
                    : "چند صندوق فعال وجود دارد؛ صندوق پرداخت را انتخاب کنید.");
            cashBoxId = boxes[0];
        }
        var paymentShapeError = OperatorPaymentValidator.Validate(
            request.Method, methodType, cashBoxId, request.BankAccountId, request.Cheque);
        if (paymentShapeError is not null)
        {
            return (null, paymentShapeError);
        }
        if (methodType == PaymentMethod.Cash && await CashBoxExistsAsync(cashBoxId!.Value, ct) is { } cashBoxError)
        {
            return (null, cashBoxError);
        }
        if (methodType == PaymentMethod.BankTransfer && await BankAccountExistsAsync(request.BankAccountId!.Value, ct) is { } bankError)
        {
            return (null, bankError);
        }

        // Idempotency pre-check (CLAUDE.md rule 24) — the common sequential-duplicate case.
        var existing = await FindExistingPaymentResultAsync(request, ct);
        if (existing is not null)
        {
            return (existing, null);
        }

        var hint = await dbContext.Installments
            .Include(i => i.Policy)
            .FirstOrDefaultAsync(i => i.Id == request.InstallmentIdHint, ct);
        if (hint is null)
        {
            return (null, "قسط یافت نشد.");
        }

        var customerId = hint.Policy.CustomerId;

        // Explicit allocations may still split across a customer's policies, so the candidate set
        // stays customer-wide for validation; the default walk below is pinned to the hinted
        // installment's own policy so a receipt never silently pays a sibling policy.
        // Cancelled policies are excluded: their pending commission slices were forfeited on
        // rejection and nothing on them is collectible, so allocating a new receipt onto one would
        // take money for a policy the agency refused and flip its commission Payable (CLAUDE.md
        // money rules).
        var unsettled = await dbContext.Installments
            .Include(i => i.Policy)
            .Where(i => i.Policy.CustomerId == customerId
                && i.Status != InstallmentStatus.Settled
                && i.Policy.Status != PolicyStatus.Cancelled)
            .OrderBy(i => i.DueDate)
            .ToListAsync(ct);

        List<(Guid InstallmentId, decimal Amount)> allocationPlan;
        decimal unallocated;

        if (request.Allocations is { Count: > 0 })
        {
            var byId = unsettled.ToDictionary(i => i.Id);
            var validationError = ValidateExplicitAllocations(request, byId);
            if (validationError is not null)
            {
                return (null, validationError);
            }

            allocationPlan = request.Allocations.Select(a => (a.InstallmentId, a.Amount)).ToList();
            unallocated = request.Amount - allocationPlan.Sum(a => a.Amount);
        }
        else
        {
            var balances = unsettled
                .Where(i => i.PolicyId == hint.PolicyId)
                .OrderBy(i => i.DueDate)
                .Select(i => new InstallmentBalance(i.Id, i.Balance))
                .ToList();
            var plan = PaymentAllocator.Allocate(request.Amount, balances);
            allocationPlan = plan.Allocations.ToList();
            unallocated = plan.UnallocatedAmount;
        }

        var installmentsById = unsettled.ToDictionary(i => i.Id);

        var payment = new Payment
        {
            AgencyId = hint.AgencyId,
            CustomerId = customerId,
            InstallmentIdHint = request.InstallmentIdHint,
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
        if (payment.MethodType == PaymentMethod.Cheque)
        {
            if (request.Cheque is null)
            {
                return (null, "برای پرداخت چکی، مشخصات چک الزامی است.");
            }

            var chequeError = ChequeDetailsValidator.Validate(request.Cheque)
                ?? await CashBoxExistsAsync(request.Cheque.CashBoxId, ct);
            if (chequeError is not null)
            {
                return (null, chequeError);
            }

            dbContext.PaymentCheques.Add(new PaymentCheque
            {
                AgencyId = hint.AgencyId,
                Payment = payment,
                PolicyId = hint.PolicyId,
                ChequeNumber = request.Cheque.ChequeNumber.Trim(),
                BankName = request.Cheque.BankName.Trim(),
                DueDate = request.Cheque.DueDate,
                PresenterName = request.Cheque.PresenterName.Trim(),
                CashBoxId = request.Cheque.CashBoxId,
                Status = CollateralStatus.Held,
            });
        }

        dbContext.Payments.Add(payment);

        var occurredAt = DateTimeOffset.UtcNow;
        var lines = new List<AllocationLineDto>();
        foreach (var (installmentId, amount) in allocationPlan)
        {
            var installment = installmentsById[installmentId];
            installment.PaidAmount += amount;
            installment.Status = RecomputeStatus(installment.PaidAmount, installment.Amount);

            // docs/TASKS.md Task 13 — full settlement flips this installment's commission slice to
            // payable (docs/PHASE-1-SPEC.md §3.4). `unsettled` was queried as Status != Settled, so
            // reaching Settled here is always a fresh transition, never a re-trigger.
            if (installment.Status == InstallmentStatus.Settled)
            {
                var commissionEntry = await dbContext.CommissionEntries
                    .FirstOrDefaultAsync(c => c.InstallmentId == installmentId, ct);
                if (commissionEntry is { Status: CommissionStatus.Pending })
                {
                    commissionEntry.Status = CommissionStatus.Payable;
                    commissionEntry.EligibleAt = occurredAt;
                }

                var agencyCommissionEntry = await dbContext.AgencyCommissionEntries
                    .FirstOrDefaultAsync(c => c.InstallmentId == installmentId, ct);
                if (agencyCommissionEntry is { Status: CommissionStatus.Pending })
                {
                    agencyCommissionEntry.Status = CommissionStatus.Payable;
                    agencyCommissionEntry.EligibleAt = occurredAt;
                    // A settled installment releases its whole slice — the proportional rule only
                    // divides the full-policy slice, this one is already an exact share.
                    agencyCommissionEntry.ReleasedAmount = agencyCommissionEntry.Amount;
                }
            }

            dbContext.PaymentAllocations.Add(new PaymentAllocation
            {
                AgencyId = hint.AgencyId,
                Payment = payment,
                InstallmentId = installmentId,
                Amount = amount,
            });

            dbContext.AuditEntries.Add(new AuditEntry
            {
                AgencyId = installment.AgencyId,
                UserId = currentUser.UserId,
                UserDisplayName = currentUser.DisplayName,
                EntityType = nameof(Payment),
                EntityId = payment.Id,
                PolicyId = installment.PolicyId,
                Action = AuditAction.PaymentRecorded,
                Description = $"ثبت پرداخت قسط شمارهٔ {installment.SeqNo}",
                OccurredAt = occurredAt,
                IpAddress = CurrentRequestContext.IpAddress,
            });

            lines.Add(new AllocationLineDto(installmentId, installment.SeqNo, installment.Policy.PolicyNumber, amount));
        }

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            DetachPendingChanges(dbContext.ChangeTracker);

            // A concurrent duplicate submission raced the pre-check above — the unique index caught
            // it at the database. Treat it as success, per rule 24, not as a failure.
            var raced = await FindExistingPaymentResultAsync(request, ct);
            if (raced is not null)
            {
                return (raced, null);
            }

            // The generic database message is a dead end for the operator — name the two failure
            // shapes a user can actually act on (rule 15) instead of one blanket message.
            if (ex.InnerException is SqlException { Number: 547 })
            {
                return (null, "صندوق یا حساب بانکی انتخاب‌شده یافت نشد؛ مقادیر را بازبینی کنید.");
            }

            if (ex.InnerException is SqlException { Number: 8152 or 2628 })
            {
                return (null, "طول یکی از مقادیر ارسالی بیش از حد مجاز است.");
            }

            return (null, "خطای پایگاه‌داده هنگام ثبت پرداخت.");
        }

        // A settled/partial installment changes the risk features immediately; refresh the
        // snapshot now instead of waiting for the monthly scheduled run.
        await riskTrigger.TryAssessAsync(
            customerId, currentUser.UserId, currentUser.DisplayName, "ثبت پرداخت قسط", ct);

        return (new PaymentResultDto(payment.Id, payment.Amount, lines, unallocated), null);
    }

    private async Task<PaymentResultDto?> FindExistingPaymentResultAsync(RecordPaymentRequest request, CancellationToken ct)
    {
        var query = dbContext.Payments
            .Include(p => p.Allocations).ThenInclude(a => a.Installment).ThenInclude(i => i.Policy)
            .AsQueryable();

        // The idempotency key is the authoritative check. Without one, fall back to the same
        // tuple the client used to send, but only as a pre-check: it is no longer unique, so a
        // legitimate repeat payment is never swallowed.
        var existing = request.ClientRequestId is { } clientRequestId
            ? await query.FirstOrDefaultAsync(p => p.ClientRequestId == clientRequestId, ct)
            : await query.FirstOrDefaultAsync(
                p => p.InstallmentIdHint == request.InstallmentIdHint && p.PaidOn == request.PaidOn && p.Amount == request.Amount,
                ct);
        if (existing is null)
        {
            return null;
        }

        var lines = existing.Allocations
            .Where(a => !a.IsDeleted)
            .Select(a => new AllocationLineDto(a.InstallmentId, a.Installment.SeqNo, a.Installment.Policy.PolicyNumber, a.Amount))
            .ToList();
        var unallocated = existing.Amount - lines.Sum(l => l.Amount);

        return new PaymentResultDto(existing.Id, existing.Amount, lines, unallocated);
    }

    private static string? ValidateExplicitAllocations(RecordPaymentRequest request, IReadOnlyDictionary<Guid, Installment> unsettledById)
    {
        decimal sum = 0;
        foreach (var line in request.Allocations!)
        {
            if (!unsettledById.TryGetValue(line.InstallmentId, out var installment))
            {
                return "قسط انتخاب‌شده برای تخصیص در دسترس نیست.";
            }

            if (line.Amount <= 0 || line.Amount > installment.Balance)
            {
                return "مبلغ تخصیص‌یافته به هر قسط نامعتبر است.";
            }

            sum += line.Amount;
        }

        if (sum > request.Amount)
        {
            return "مجموع تخصیص‌ها از مبلغ پرداخت بیشتر است.";
        }

        return null;
    }

    /// <summary>CLAUDE.md rule 11 — a cheque's CashBoxId must point at a real cash box inside the
    /// caller's agency. RLS scopes the lookup; an invisible box reads as "not found", never as an
    /// FK violation the user can't act on.</summary>
    private async Task<string?> CashBoxExistsAsync(Guid cashBoxId, CancellationToken ct) =>
        await dbContext.CashBoxes.AsNoTracking().AnyAsync(c => c.Id == cashBoxId && c.IsActive, ct)
            ? null
            : "صندوق فعال انتخاب‌شده یافت نشد.";

    private async Task<string?> BankAccountExistsAsync(Guid bankAccountId, CancellationToken ct) =>
        await dbContext.BankAccounts.AsNoTracking().AnyAsync(a => a.Id == bankAccountId && a.IsActive, ct)
            ? null
            : "حساب بانکی فعال انتخاب‌شده یافت نشد.";

    private static InstallmentStatus RecomputeStatus(decimal paidAmount, decimal amount) =>
        paidAmount <= 0 ? InstallmentStatus.Unpaid : paidAmount >= amount ? InstallmentStatus.Settled : InstallmentStatus.Partial;

    private static void DetachPendingChanges(ChangeTracker changeTracker)
    {
        foreach (var entry in changeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });
}

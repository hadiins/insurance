using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Payments;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Risk;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// Stage 5/7 — چک بابت پرداخت قسط، distinct from Collateral (which is guarantee-only cheques never
/// meant to be cashed). Status lifecycle mirrors Collateral's (Held → AtBank → Cleared/Bounced); a
/// transition to Bounced drives the same unwind PaymentsController.Reverse performs, via the shared
/// PaymentReversalService, so a bounced cheque is never a second, divergent reversal path.
/// </summary>
[ApiController]
[Route("api/payment-cheques")]
public sealed class PaymentChequesController(
    AppDbContext dbContext, ICurrentUserContext currentUser, PaymentReversalService reversalService,
    RiskAssessmentTrigger riskTrigger) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.PolicyRead)]
    public async Task<ActionResult<IReadOnlyList<PaymentChequeDto>>> List([FromQuery] string? status, CancellationToken ct)
    {
        // A bounced cheque's Payment is soft-deleted by the reversal — the global soft-delete
        // filter would drop the row through the Payment join, hiding it from this list right
        // when its status matters most. Agency isolation stays DB-side (RLS is unaffected);
        // the root's own soft-delete is re-applied explicitly.
        var query = dbContext.PaymentCheques.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(c => !c.IsDeleted && c.AgencyId == currentUser.ActiveOrganizationId)
            .Include(c => c.Payment)
            .Include(c => c.Policy)
            .Include(c => c.CashBox)
            .AsQueryable();

        // An unknown status is an error, not a silently unfiltered list (CLAUDE.md rule 15) — same
        // contract as ChequesController.List and InstallmentsController's WorklistFilters.
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<CollateralStatus>(status.Trim(), ignoreCase: true, out var parsedStatus))
            {
                return ValidationProblem($"وضعیت «{status}» شناخته‌شده نیست.");
            }

            query = query.Where(c => c.Status == parsedStatus);
        }

        var items = await query
            .OrderBy(c => c.DueDate)
            .Select(c => new PaymentChequeDto(
                c.Id, c.PolicyId, c.Policy.PolicyNumber, c.Payment.Customer.FullName,
                c.ChequeNumber, c.BankName, c.DueDate, c.PresenterName,
                c.CashBox.Name, c.Payment.Amount, c.Status.ToString()))
            .ToListAsync(ct);

        return Ok(items);
    }

    [HttpPut("{id:guid}/status")]
    [Authorize(Policy = Permissions.PaymentWrite)]
    public async Task<ActionResult<PaymentChequeDto>> UpdateStatus(Guid id, UpdatePaymentChequeStatusRequest request, CancellationToken ct)
    {
        if (!Enum.TryParse<CollateralStatus>(request.Status, ignoreCase: true, out var status))
        {
            return ValidationProblem("وضعیت نامعتبر است.");
        }

        // Same visibility rule as List: a bounced cheque's Payment is soft-deleted by the
        // reversal, and the filtered query path drops the cheque row through the (required)
        // Payment join — the user would get a misleading 404 exactly when the terminal-Bounced
        // message below matters. Agency isolation is re-applied explicitly (RLS still guards).
        var cheque = await dbContext.PaymentCheques
            .IgnoreQueryFilters()
            .Include(c => c.Payment).ThenInclude(p => p.Customer)
            .Include(c => c.Policy)
            .Include(c => c.CashBox)
            .Where(c => !c.IsDeleted && c.AgencyId == currentUser.ActiveOrganizationId)
            .FirstOrDefaultAsync(c => c.Id == id, ct);
        if (cheque is null)
        {
            return NotFound();
        }

        var customerId = cheque.Payment.CustomerId;

        // A bounced or returned cheque already unwound its payment (soft-deleted, installments
        // re-opened, commission back to Pending). Any later status change here would show a healthy
        // cheque on top of a reversed ledger with no path to un-reverse it — both are terminal, and
        // the money comes back as a replacement payment instead.
        if (cheque.Status is CollateralStatus.Bounced or CollateralStatus.Returned)
        {
            return ValidationProblem(cheque.Status == CollateralStatus.Returned
                ? "چک عودت‌شده به مشتری پایانی است؛ برای این قسط پرداخت جایگزین ثبت کنید."
                : "چک برگشتی پایانی است؛ برای این قسط پرداخت جایگزین ثبت کنید.");
        }

        cheque.Status = status;

        // Both terminal outcomes mean the money never arrived: Bounced = the bank refused it,
        // Returned = the agency handed it back to the customer. Either way the payment it backed
        // must be undone — same path a manual reversal takes, never a second copy of the unwind
        // logic (soft-delete the Payment, re-open installments, send commission back to Pending).
        if (status is CollateralStatus.Bounced or CollateralStatus.Returned)
        {
            await reversalService.ReverseAsync(cheque.PaymentId, currentUser.UserId, currentUser.DisplayName, ct);
        }

        await dbContext.SaveChangesAsync(ct);

        // A bounced/returned cheque re-opens installments and adds a bounced-cheque feature —
        // refresh the risk snapshot right now instead of waiting for the monthly run.
        if (status is CollateralStatus.Bounced or CollateralStatus.Returned)
        {
            await riskTrigger.TryAssessAsync(
                customerId, currentUser.UserId, currentUser.DisplayName, "چک برگشتی یا عودت‌شده", ct);
        }

        return Ok(new PaymentChequeDto(
            cheque.Id, cheque.PolicyId, cheque.Policy.PolicyNumber, cheque.Payment.Customer.FullName,
            cheque.ChequeNumber, cheque.BankName, cheque.DueDate, cheque.PresenterName,
            cheque.CashBox.Name, cheque.Payment.Amount, cheque.Status.ToString()));
    }

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });
}

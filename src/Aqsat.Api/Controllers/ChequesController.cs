using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// فهرست واحد چک‌ها — Cheques live in two tables with different jobs: Collateral (guarantee
/// cheques, never meant to be cashed) and PaymentCheque (received toward a payment). This view
/// merges both so nothing recorded anywhere hides from «چک‌های پیشِ رو» / «چک‌های برگشتی».
/// Status updates are NOT re-implemented here — the row's Source routes to the existing
/// Collateral/PaymentCheques status endpoints, keeping PaymentCheque's bounce-driven reversal
/// (PaymentReversalService) the single unwind path.
/// </summary>
[ApiController]
[Route("api/cheques")]
[Authorize(Policy = Permissions.PolicyRead)]
public sealed class ChequesController(AppDbContext dbContext, ICurrentUserContext currentUser) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<UnifiedChequeRowDto>>> List(
        [FromQuery] string? status, [FromQuery] int? upcomingDays, CancellationToken ct)
    {
        var today = IranClock.Today();
        DateOnly? horizon = upcomingDays is { } days ? today.AddDays(days) : null;

        // An unknown status is an error, not a silently unfiltered list (CLAUDE.md rule 15): the
        // response would otherwise look exactly like "this filter matched every cheque".
        CollateralStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<CollateralStatus>(status.Trim(), ignoreCase: true, out var parsed))
            {
                return ValidationProblem($"وضعیت «{status}» شناخته‌شده نیست.");
            }

            parsedStatus = parsed;
        }

        var collateralRows = await dbContext.Collaterals.AsNoTracking()
            .Where(c => c.Type == CollateralType.ChequeSayadi)
            .Where(c => parsedStatus == null || c.Status == parsedStatus)
            .Where(c => horizon == null
                || (c.DueDate != null && c.DueDate >= today && c.DueDate <= horizon
                    && c.Status != CollateralStatus.Cleared && c.Status != CollateralStatus.Bounced
                    && c.Status != CollateralStatus.Returned))
            // No ORDER BY in SQL: both sources are merged and sorted in memory below, and a sort
            // over this join asked for a memory grant the low-memory host couldn't serve
            // (RESOURCE_SEMAPHORE until the 90s timeout).
            .Select(c => new UnifiedChequeRowDto(
                "Collateral", c.Id, c.PolicyId, c.Policy.PolicyNumber, c.Policy.Customer.FullName,
                c.ChequeSerial, c.SayadId, c.BankName ?? "", c.Amount, c.DueDate, c.Status.ToString(), null, null))
            .ToListAsync(ct);

        // IgnoreQueryFilters: a bounced payment cheque reverses its Payment, and the global
        // soft-delete filter would otherwise drop the row through the Payment join — hiding the
        // cheque from «چک‌های برگشتی», the very view that must show it. RLS still isolates
        // agencies (it is DB-side, unaffected); only the PaymentCheque row's own soft-delete is
        // re-applied explicitly below.
        var paymentRows = await dbContext.PaymentCheques.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(c => !c.IsDeleted)
            .Where(c => c.AgencyId == currentUser.ActiveOrganizationId)
            .Where(c => parsedStatus == null || c.Status == parsedStatus)
            .Where(c => horizon == null
                || (c.DueDate >= today && c.DueDate <= horizon
                    && c.Status != CollateralStatus.Cleared && c.Status != CollateralStatus.Bounced
                    && c.Status != CollateralStatus.Returned))
            .Select(c => new UnifiedChequeRowDto(
                "Payment", c.Id, c.PolicyId, c.Policy.PolicyNumber, c.Payment.Customer.FullName,
                c.ChequeNumber, null, c.BankName, c.Payment.Amount, c.DueDate, c.Status.ToString(),
                c.PresenterName, c.CashBox.Name))
            .ToListAsync(ct);

        var rows = collateralRows.Concat(paymentRows)
            .OrderBy(r => r.DueDate ?? DateOnly.MaxValue)
            .ToList();

        return Ok(rows);
    }

    /// <summary>نمای سریع یک چک — the whole row plus its audit history, so the list can open a
    /// slide-over instead of navigating away (AGENTS.md §1.4). `source` disambiguates when the two
    /// tables happen to hold the same Guid, which is legal (they are separate keys): without it a
    /// payment cheque and a guarantee cheque could not be told apart by id alone.</summary>
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ChequeDetailDto>> Detail(
        Guid id, [FromQuery] string? source, CancellationToken ct)
    {
        var wanted = source?.Trim();
        var isCollateral = !string.Equals(wanted, "Payment", StringComparison.OrdinalIgnoreCase);

        UnifiedChequeRowDto? row = null;
        if (isCollateral)
        {
            row = await dbContext.Collaterals.AsNoTracking()
                .Where(c => c.Id == id && c.Type == CollateralType.ChequeSayadi)
                .Select(c => new UnifiedChequeRowDto(
                    "Collateral", c.Id, c.PolicyId, c.Policy.PolicyNumber, c.Policy.Customer.FullName,
                    c.ChequeSerial, c.SayadId, c.BankName ?? "", c.Amount, c.DueDate, c.Status.ToString(), null, null))
                .FirstOrDefaultAsync(ct);
        }

        if (row is null)
        {
            // Same IgnoreQueryFilters reasoning as List(): a bounced payment cheque looks soft-deleted
            // through the reversed Payment, yet its own row is still live and must stay inspectable.
            row = await dbContext.PaymentCheques.AsNoTracking()
                .IgnoreQueryFilters()
                .Where(c => c.Id == id && !c.IsDeleted)
                .Where(c => c.AgencyId == currentUser.ActiveOrganizationId)
                .Select(c => new UnifiedChequeRowDto(
                    "Payment", c.Id, c.PolicyId, c.Policy.PolicyNumber, c.Payment.Customer.FullName,
                    c.ChequeNumber, null, c.BankName, c.Payment.Amount, c.DueDate, c.Status.ToString(),
                    c.PresenterName, c.CashBox.Name))
                .FirstOrDefaultAsync(ct);
        }

        if (row is null)
        {
            return NotFound(new ProblemDetails
            {
                Status = StatusCodes.Status404NotFound,
                Title = "چکی با این شناسه یافت نشد.",
            });
        }

        var timeline = await dbContext.AuditEntries.AsNoTracking()
            .Where(a => a.AgencyId == currentUser.ActiveOrganizationId && a.EntityId == id)
            .OrderByDescending(a => a.OccurredAt)
            .Take(20)
            .Select(a => new TimelineEntryDto(a.UserDisplayName, a.OccurredAt, a.Description))
            .ToListAsync(ct);

        return Ok(new ChequeDetailDto(row, timeline));
    }

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });
}

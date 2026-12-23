using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// «پرداخت به بیمه‌گر» — the agency's own outgoing remittance of already-collected installment/
/// premium money to the insurer, within the settlement deadline (CLAUDE.md's "3-day" rule). Each
/// batch links to specific settled installments (or down-payment/full-payment receipts), never a
/// bare lump sum, so a per-policy/per-installment remittance history stays queryable.
/// </summary>
[ApiController]
[Route("api/insurer-remittances")]
[Authorize(Policy = Permissions.FinanceRead)]
public sealed class InsurerRemittancesController(AppDbContext dbContext, ICurrentUserContext currentUser) : ControllerBase
{
    [HttpGet("pending")]
    public async Task<ActionResult<IReadOnlyList<PendingRemittanceRow>>> Pending(CancellationToken ct)
    {
        // One projected query instead of loading every settled installment with its policy,
        // customer and line as tracked entities plus a second query with a huge IN list of ids.
        // The correlated MAX runs inside SQL Server and the response time no longer grows with
        // the number of settled installments (this endpoint was the slowest in the APM panel).
        var settledRows = await dbContext.Installments
            .AsNoTracking()
            .Where(i => i.Status == Domain.Enums.InstallmentStatus.Settled)
            .Where(i => !dbContext.InsurerRemittanceLines.Any(l => l.InstallmentId == i.Id))
            .Select(i => new
            {
                i.PolicyId, i.Policy.PolicyNumber, CustomerName = i.Policy.Customer.FullName,
                LineName = i.Policy.InsuranceLine.NameFa, i.Id, i.SeqNo, i.Amount,
                LastPaidOn = dbContext.PaymentAllocations
                    .Where(a => a.InstallmentId == i.Id)
                    .Max(a => (DateOnly?)a.Payment.PaidOn),
            })
            .ToListAsync(ct);
        var rows = settledRows.Select(i => new PendingRemittanceRow(
            i.PolicyId, i.PolicyNumber, i.CustomerName, i.LineName,
            i.Id, i.SeqNo, i.Amount, i.LastPaidOn ?? default)).ToList();

        // Down-payment and non-installment full-payment receipts have no PaymentAllocation rows —
        // InstallmentIdHint holds the policy's own Id in both cases (no real FK, PaymentConfiguration.cs).
        // Joined and projected in SQL, same shape as the installment rows above.
        rows.AddRange(await dbContext.Payments
            .AsNoTracking()
            .Where(p => !p.Allocations.Any())
            .Where(p => !dbContext.InsurerRemittanceLines.Any(l => l.InstallmentId == null && l.PolicyId == p.InstallmentIdHint))
            .Join(dbContext.Policies.AsNoTracking(), p => p.InstallmentIdHint, pol => pol.Id,
                (p, pol) => new PendingRemittanceRow(
                    pol.Id, pol.PolicyNumber, pol.Customer.FullName, pol.InsuranceLine.NameFa,
                    null, null, p.Amount, p.PaidOn))
            .ToListAsync(ct));

        return Ok(rows.OrderBy(r => r.CollectedOn).ToList());
    }

    /// <summary>The pending-remittance liability rolled up per insurer — what the agency still
    /// owes each insurer. Policy.InsurerName is the grouping key; policies issued before the
    /// column existed (and imports) fall back to the agency's own Organization.InsurerName.</summary>
    [HttpGet("by-insurer")]
    public async Task<ActionResult<IReadOnlyList<InsurerLiabilityRow>>> ByInsurer(CancellationToken ct)
    {
        var orgInsurer = await dbContext.Organizations.AsNoTracking()
            .Where(o => o.Id == currentUser.ActiveOrganizationId)
            .Select(o => o.InsurerName)
            .FirstOrDefaultAsync(ct);

        var pending = await dbContext.Installments
            .AsNoTracking()
            .Where(i => i.Status == Domain.Enums.InstallmentStatus.Settled)
            .Where(i => !dbContext.InsurerRemittanceLines.Any(l => l.InstallmentId == i.Id))
            .Select(i => new { i.Id, Insurer = i.Policy.InsurerName ?? orgInsurer ?? "نامشخص", i.Amount, Deadline = i.SettlementDeadline })
            .ToListAsync(ct);

        // Down-payment and non-installment full-payment receipts have no PaymentAllocation rows —
        // InstallmentIdHint holds the policy's own Id in both cases (no real FK, PaymentConfiguration.cs).
        // Receivable-settlement receipts are agency money, never remitted to the insurer, so they are
        // excluded here even though they too carry no allocations.
        var barePayments = await dbContext.Payments
            .AsNoTracking()
            .Where(p => !p.Allocations.Any() && !p.IsDeleted)
            .Where(p => p.CustomerReceivableId == null)
            .Where(p => !dbContext.InsurerRemittanceLines.Any(l => l.InstallmentId == null && l.PolicyId == p.InstallmentIdHint))
            .Join(dbContext.Policies, p => p.InstallmentIdHint, pol => pol.Id,
                (p, pol) => new { Insurer = pol.InsurerName ?? orgInsurer ?? "نامشخص", p.Amount, CollectedOn = p.PaidOn })
            .ToListAsync(ct);

        // For settled installments, use the last actual collection date (same as Pending) rather
        // than the deadline — the liability clock starts when the money came in.
        var lastPaidByInstallment = await dbContext.PaymentAllocations
            .AsNoTracking()
            .GroupBy(a => a.InstallmentId)
            .Select(g => new { InstallmentId = g.Key, LastPaidOn = g.Max(a => a.Payment.PaidOn) })
            .ToListAsync(ct);
        var lastPaid = lastPaidByInstallment.ToDictionary(x => x.InstallmentId, x => x.LastPaidOn);

        var pendingRows = pending.Select(i => (i.Insurer, i.Amount, CollectedOn: lastPaid.GetValueOrDefault(i.Id, i.Deadline))).ToList();

        var remitted = await dbContext.InsurerRemittanceLines
            .AsNoTracking()
            .Join(dbContext.Policies, l => l.PolicyId, pol => pol.Id,
                (l, pol) => new { Insurer = pol.InsurerName ?? orgInsurer ?? "نامشخص", l.Amount })
            .ToListAsync(ct);

        var remitDays = await dbContext.OrgSettings.AsNoTracking()
            .Where(s => s.OrganizationId == currentUser.ActiveOrganizationId)
            .Select(s => (int?)s.InsurerRemittanceDays)
            .FirstOrDefaultAsync(ct) ?? 7;

        var result = pendingRows.Concat(barePayments.Select(p => (p.Insurer, p.Amount, p.CollectedOn)))
            .GroupBy(x => x.Insurer)
            .Select(g => new InsurerLiabilityRow(
                g.Key,
                g.Count(),
                g.Sum(x => x.Amount),
                g.Min(x => (DateOnly?)x.CollectedOn),
                remitted.Where(r => r.Insurer == g.Key).Sum(r => r.Amount),
                g.Min(x => (DateOnly?)x.CollectedOn)?.AddDays(remitDays)))
            .OrderByDescending(r => r.PendingAmount)
            .ToList();

        return Ok(result);
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<InsurerRemittanceDto>>> List(CancellationToken ct)
    {
        // No Includes: the five-way join (lines, policies, installments, boxes, accounts) under
        // ORDER BY made SQL Server request a sort memory grant the low-memory host's ~9 MB grant
        // pool can't serve (RESOURCE_SEMAPHORE until the 90s timeout). Each table is read on its own.
        var remittances = await dbContext.InsurerRemittances.AsNoTracking()
            .OrderByDescending(r => r.Date)
            .ToListAsync(ct);
        var remittanceIds = remittances.Select(r => r.Id).ToList();

        var lines = remittanceIds.Count == 0 ? []
            : await dbContext.InsurerRemittanceLines.AsNoTracking()
                .Where(l => remittanceIds.Contains(l.InsurerRemittanceId))
                .Select(l => new { l.InsurerRemittanceId, l.PolicyId, l.InstallmentId, l.Amount })
                .ToListAsync(ct);

        var policyIds = lines.Select(l => l.PolicyId).Distinct().ToList();
        var policyNumbers = policyIds.Count == 0 ? new()
            : await dbContext.Policies.AsNoTracking().Where(p => policyIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.PolicyNumber, ct);
        var installmentIds = lines.Where(l => l.InstallmentId != null).Select(l => l.InstallmentId!.Value).Distinct().ToList();
        var seqNos = installmentIds.Count == 0 ? new()
            : await dbContext.Installments.AsNoTracking().Where(i => installmentIds.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, i => i.SeqNo, ct);
        var boxIds = remittances.Where(r => r.CashBoxId != null).Select(r => r.CashBoxId!.Value).Distinct().ToList();
        var boxes = boxIds.Count == 0 ? new()
            : await dbContext.CashBoxes.AsNoTracking().Where(b => boxIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, ct);
        var accountIds = remittances.Where(r => r.BankAccountId != null).Select(r => r.BankAccountId!.Value).Distinct().ToList();
        var accounts = accountIds.Count == 0 ? new()
            : await dbContext.BankAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => $"{a.BankName} — {a.AccountNumber}", ct);

        var linesByRemittance = lines.ToLookup(l => l.InsurerRemittanceId);
        var result = remittances.Select(r => new InsurerRemittanceDto(
            r.Id, r.Date, r.Amount, r.MethodType.ToString(),
            r.CashBoxId is { } bid ? boxes.GetValueOrDefault(bid) : null,
            r.BankAccountId is { } aid ? accounts.GetValueOrDefault(aid) : null,
            r.ReferenceNo,
            linesByRemittance[r.Id].Select(l => new InsurerRemittanceLineDto(
                l.PolicyId, policyNumbers.GetValueOrDefault(l.PolicyId, ""),
                l.InstallmentId is { } iid && seqNos.TryGetValue(iid, out var seq) ? seq : null,
                l.Amount)).ToList()));

        return Ok(result.ToList());
    }

    [HttpPost]
    [Authorize(Policy = Permissions.PaymentWrite)]
    public async Task<ActionResult<InsurerRemittanceDto>> Create(CreateInsurerRemittanceRequest request, CancellationToken ct)
    {
        if (request.Lines.Count == 0)
        {
            return ValidationProblem("حداقل یک ردیف باید انتخاب شود.");
        }

        var installmentIds = request.Lines.Where(l => l.InstallmentId is not null).Select(l => l.InstallmentId!.Value).ToList();
        var alreadyRemitted = await dbContext.InsurerRemittanceLines.AsNoTracking()
            .Where(l => l.InstallmentId != null && installmentIds.Contains(l.InstallmentId!.Value))
            .Select(l => l.InstallmentId!.Value)
            .ToListAsync(ct);
        if (alreadyRemitted.Count > 0)
        {
            return ValidationProblem("یک یا چند قسط انتخاب‌شده قبلاً به بیمه‌گر واریز شده است.");
        }

        var remittance = new InsurerRemittance
        {
            AgencyId = currentUser.ActiveOrganizationId,
            Date = request.Date,
            Amount = request.Lines.Sum(l => l.Amount),
            MethodType = request.MethodType,
            CashBoxId = request.CashBoxId,
            BankAccountId = request.BankAccountId,
            ReferenceNo = request.ReferenceNo,
        };

        foreach (var line in request.Lines)
        {
            remittance.Lines.Add(new InsurerRemittanceLine
            {
                AgencyId = currentUser.ActiveOrganizationId,
                InsurerRemittance = remittance,
                PolicyId = line.PolicyId,
                InstallmentId = line.InstallmentId,
                Amount = line.Amount,
            });
        }

        dbContext.InsurerRemittances.Add(remittance);

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return ValidationProblem("یک یا چند قسط انتخاب‌شده هم‌زمان توسط کاربر دیگری واریز شده است.");
        }

        var saved = await dbContext.InsurerRemittances.AsNoTracking()
            .Include(r => r.CashBox)
            .Include(r => r.BankAccount)
            .Include(r => r.Lines).ThenInclude(l => l.Policy)
            .Include(r => r.Lines).ThenInclude(l => l.Installment)
            .FirstAsync(r => r.Id == remittance.Id, ct);

        return Ok(new InsurerRemittanceDto(
            saved.Id, saved.Date, saved.Amount, saved.MethodType.ToString(), saved.CashBox?.Name,
            saved.BankAccount is null ? null : $"{saved.BankAccount.BankName} — {saved.BankAccount.AccountNumber}",
            saved.ReferenceNo,
            saved.Lines.Select(l => new InsurerRemittanceLineDto(l.PolicyId, l.Policy.PolicyNumber, l.Installment?.SeqNo, l.Amount)).ToList()));
    }

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });
}

using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Infrastructure.Portal;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aqsat.Api.Controllers;

/// <summary>
/// The agency's own verification-credit balance and history (owner decision 2026-10-13, change 1).
/// Agency-scoped: every read resolves to the caller's active organization (currentUser), never a
/// client-supplied id, so an agency can only ever see its own credits. The header chip polls
/// GET /balance on every render; the «اعتبار اعتبارسنجی» page reads GET /history.
///
/// Read-only by design — an agency never grants or spends credits through an HTTP call: grants are
/// the owner's job (AgenciesManagementController) and spends happen inside the verification chain
/// (PolicyVerificationService). Keeping writes off this surface means a compromised agency session
/// cannot mint itself credits.
/// </summary>
[ApiController]
[Route("api/agency/credits")]
[Authorize]
public sealed class AgencyCreditController(
    AgencyCreditService creditService, ICurrentUserContext currentUser) : ControllerBase
{
    /// <summary>Live balance + last-grant size for the header chip. Returns zero for a fresh agency
    /// that has never been granted any credits (EverGranted=false), which the chip renders as a
    /// locked «۰» rather than a percentage.</summary>
    [HttpGet("balance")]
    public async Task<ActionResult<AgencyCreditBalanceDto>> GetBalance(CancellationToken ct)
    {
        var dto = await creditService.GetBalanceDtoAsync(currentUser.ActiveOrganizationId, ct);
        return Ok(new AgencyCreditBalanceDto(dto.Balance, dto.LastGrantQuantity, dto.EverGranted));
    }

    /// <summary>Balance + recent ledger rows (newest first) for the credit-history page.</summary>
    [HttpGet("history")]
    [Authorize(Policy = Permissions.PolicyRead)]
    public async Task<ActionResult<AgencyCreditHistoryDto>> GetHistory(
        [FromQuery] int take, CancellationToken ct)
    {
        var (balance, items) = await creditService.GetHistoryAsync(currentUser.ActiveOrganizationId, take, ct);
        var rows = items.Select(t => new AgencyCreditTransactionDto(
            t.BizId, t.Kind.ToString(), t.Delta, t.BalanceAfter, t.Note,
            t.PolicyId, t.CustomerId, t.GrantedByUserId, t.OccurredAtUtc.ToString("yyyy-MM-dd HH:mm"))).ToList();
        return Ok(new AgencyCreditHistoryDto(balance, rows));
    }
}

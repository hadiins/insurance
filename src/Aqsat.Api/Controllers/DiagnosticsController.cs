using Aqsat.Application.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Aqsat.Api.Controllers;

/// <summary>
/// Exists only to make Task 4's own check exercisable over real HTTP before any real business
/// endpoint (Payments, Policies, ...) exists to gate on a permission. Later tasks' real endpoints
/// make this redundant.
/// </summary>
[ApiController]
[Route("api/_diagnostics")]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class DiagnosticsController(IWebHostEnvironment env) : ControllerBase
{
    [HttpGet("payment-write-probe")]
    [Authorize(Policy = Permissions.PaymentWrite)]
    public IActionResult PaymentWriteProbe() => env.IsDevelopment() ? Ok(new { ok = true }) : NotFound();
}

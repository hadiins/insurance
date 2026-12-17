using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>Marketer names for filters and checklists, without the mobiles and logins MarketersController (Marketer.Manage) returns.</summary>
[ApiController]
[Route("api/marketers/lookup")]
[Authorize(Policy = Permissions.ReferenceDataRead)]
public sealed class MarketerLookupController(AppDbContext dbContext) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<MarketerLookupDto>>> List(CancellationToken ct) =>
        Ok(await dbContext.Marketers.AsNoTracking()
            .OrderBy(m => m.FullName)
            .Select(m => new MarketerLookupDto(m.Id, m.FullName, m.IsActive))
            .ToListAsync(ct));
}

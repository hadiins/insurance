using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// Agency-facing read-only view of طبقه‌بندی مشاغل — global reference data, same pattern as
/// InsuranceLinesController. Writing/editing the shared table stays with the platform owner
/// (OccupationsController, Platform.Owner); every agency only ever reads it.
/// </summary>
[ApiController]
[Route("api/occupations")]
[Authorize(Policy = Permissions.ReferenceDataRead)]
public sealed class OccupationLookupController(AppDbContext dbContext) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<OccupationDto>>> List(CancellationToken ct)
    {
        var occupations = await dbContext.Occupations.AsNoTracking()
            .Where(o => o.IsActive)
            .OrderBy(o => o.SortOrder).ThenBy(o => o.Title)
            .Select(o => new OccupationDto(o.Id, o.Title, o.ClassTier, o.SortOrder, o.IsActive))
            .ToListAsync(ct);

        return Ok(occupations);
    }
}

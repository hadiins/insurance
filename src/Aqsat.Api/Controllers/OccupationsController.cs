using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Domain;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// طبقه‌بندی مشاغل — global reference data (no AgencyId), the same way InsuranceLine is: every
/// agency picks from one shared table. Managed only by the platform owner — same write boundary
/// as RoleManagementController.
/// </summary>
[ApiController]
[Route("api/platform/occupations")]
[Authorize(Policy = Permissions.PlatformOwner)]
public sealed class OccupationsController(AppDbContext dbContext) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<OccupationDto>>> List(CancellationToken ct)
    {
        var occupations = await dbContext.Occupations.AsNoTracking()
            .Where(o => !o.IsDeleted)
            .OrderBy(o => o.SortOrder).ThenBy(o => o.Title)
            .Select(o => new OccupationDto(o.Id, o.Title, o.ClassTier, o.SortOrder, o.IsActive))
            .ToListAsync(ct);

        return Ok(occupations);
    }

    [HttpPost]
    public async Task<ActionResult<OccupationDto>> Create(SaveOccupationRequest request, CancellationToken ct)
    {
        var validationError = Validate(request);
        if (validationError is not null)
        {
            return ValidationProblem(validationError);
        }

        var titleTaken = await dbContext.Occupations.AnyAsync(o => o.Title == request.Title.Trim() && !o.IsDeleted, ct);
        if (titleTaken)
        {
            return ValidationProblem("شغلی با این عنوان از قبل وجود دارد.");
        }

        var occupation = new Occupation
        {
            Title = request.Title.Trim(),
            ClassTier = request.ClassTier,
            SortOrder = request.SortOrder,
        };
        dbContext.Occupations.Add(occupation);
        await dbContext.SaveChangesAsync(ct);

        return Ok(new OccupationDto(occupation.Id, occupation.Title, occupation.ClassTier, occupation.SortOrder, occupation.IsActive));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<OccupationDto>> Update(Guid id, SaveOccupationRequest request, CancellationToken ct)
    {
        var validationError = Validate(request);
        if (validationError is not null)
        {
            return ValidationProblem(validationError);
        }

        var occupation = await dbContext.Occupations.FirstOrDefaultAsync(o => o.Id == id && !o.IsDeleted, ct);
        if (occupation is null)
        {
            return NotFound();
        }

        var titleTaken = await dbContext.Occupations.AnyAsync(o => o.Id != id && o.Title == request.Title.Trim() && !o.IsDeleted, ct);
        if (titleTaken)
        {
            return ValidationProblem("شغلی با این عنوان از قبل وجود دارد.");
        }

        occupation.Title = request.Title.Trim();
        occupation.ClassTier = request.ClassTier;
        occupation.SortOrder = request.SortOrder;

        await dbContext.SaveChangesAsync(ct);

        return Ok(new OccupationDto(occupation.Id, occupation.Title, occupation.ClassTier, occupation.SortOrder, occupation.IsActive));
    }

    [HttpPut("{id:guid}/toggle-active")]
    public async Task<ActionResult<OccupationDto>> ToggleActive(Guid id, CancellationToken ct)
    {
        var occupation = await dbContext.Occupations.FirstOrDefaultAsync(o => o.Id == id && !o.IsDeleted, ct);
        if (occupation is null)
        {
            return NotFound();
        }

        occupation.IsActive = !occupation.IsActive;
        await dbContext.SaveChangesAsync(ct);

        return Ok(new OccupationDto(occupation.Id, occupation.Title, occupation.ClassTier, occupation.SortOrder, occupation.IsActive));
    }

    private static string? Validate(SaveOccupationRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            return "عنوان شغل الزامی است.";
        }

        if (request.ClassTier is < 1 or > 8)
        {
            return "طبقهٔ شغلی باید بین ۱ تا ۸ باشد.";
        }

        return null;
    }

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });
}

using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Infrastructure.Persistence;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// لاگ فعالیت — per-record history (PoliciesController.File, CustomersController.File) is already a
/// query against this same table filtered by PolicyId (CLAUDE.md rule 28); this is the unfiltered
/// agency-wide view for oversight, gated behind Settings.Write like the rest of the settings group.
/// Filters: free text, user, entity type, date range; the same filters drive the Excel export.
/// </summary>
[ApiController]
[Route("api/settings/audit-log")]
[Authorize(Policy = Permissions.SettingsWrite)]
public sealed class AuditLogController(AppDbContext dbContext) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<AuditLogRowDto>>> List(
        [FromQuery] string? search, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] string? user, [FromQuery] string? entityType, CancellationToken ct)
    {
        // Two steps: the sort reads only (Id, OccurredAt), so SQL Server doesn't request a sort
        // memory grant sized for the wide Description column — on the low-memory host that grant
        // waited in RESOURCE_SEMAPHORE until the 90s timeout (500). Full rows are then fetched by id.
        var ids = await Filter(search, from, to, user, entityType)
            .OrderByDescending(a => a.OccurredAt)
            .Take(200)
            .Select(a => a.Id)
            .ToListAsync(ct);

        var rows = ids.Count == 0 ? []
            : await dbContext.AuditEntries.AsNoTracking()
                .Where(a => ids.Contains(a.Id))
                .Select(a => new AuditLogRowDto(a.Id, a.UserDisplayName, a.EntityType, a.Action.ToString(), a.Description, a.OccurredAt))
                .ToListAsync(ct);

        return Ok(rows.OrderByDescending(r => r.OccurredAt).ToList());
    }

    /// <summary>Distinct users and entity types, for the filter dropdowns.</summary>
    [HttpGet("facets")]
    public async Task<ActionResult<object>> Facets(CancellationToken ct)
    {
        var users = await dbContext.AuditEntries.AsNoTracking().Select(a => a.UserDisplayName).Distinct().OrderBy(u => u).Take(500).ToListAsync(ct);
        var types = await dbContext.AuditEntries.AsNoTracking().Select(a => a.EntityType).Distinct().OrderBy(t => t).Take(500).ToListAsync(ct);
        return Ok(new { users, entityTypes = types });
    }

    /// <summary>Excel export of the filtered log (capped at 50,000 rows).</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export(
        [FromQuery] string? search, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to,
        [FromQuery] string? user, [FromQuery] string? entityType, CancellationToken ct)
    {
        var rows = await Filter(search, from, to, user, entityType)
            .OrderByDescending(a => a.OccurredAt)
            .Take(50_000)
            .Select(a => new { a.OccurredAt, a.UserDisplayName, a.EntityType, a.Action, a.Description })
            .ToListAsync(ct);

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("لاگ فعالیت");
        sheet.RightToLeft = true;
        string[] headers = ["زمان", "کاربر", "نوع رکورد", "عمل", "شرح"];
        for (var c = 0; c < headers.Length; c++)
        {
            sheet.Cell(1, c + 1).Value = headers[c];
            sheet.Cell(1, c + 1).Style.Font.Bold = true;
        }
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            sheet.Cell(r + 2, 1).Value = row.OccurredAt.ToString("yyyy-MM-dd HH:mm");
            sheet.Cell(r + 2, 2).Value = row.UserDisplayName;
            sheet.Cell(r + 2, 3).Value = row.EntityType;
            sheet.Cell(r + 2, 4).Value = row.Action.ToString();
            sheet.Cell(r + 2, 5).Value = row.Description;
        }
        sheet.Columns().AdjustToContents(1, Math.Min(rows.Count + 1, 500));

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "audit-log.xlsx");
    }

    private IQueryable<AuditEntry> Filter(string? search, DateOnly? from, DateOnly? to, string? user, string? entityType)
    {
        var query = dbContext.AuditEntries.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(a => a.UserDisplayName.Contains(term) || a.Description.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(user))
        {
            var u = user.Trim();
            query = query.Where(a => a.UserDisplayName == u);
        }
        if (!string.IsNullOrWhiteSpace(entityType))
        {
            var t = entityType.Trim();
            query = query.Where(a => a.EntityType == t);
        }
        if (from is { } fromDate)
        {
            var start = new DateTimeOffset(fromDate.ToDateTime(TimeOnly.MinValue), IranClock.Offset);
            query = query.Where(a => a.OccurredAt >= start);
        }
        if (to is { } toDate)
        {
            var end = new DateTimeOffset(toDate.ToDateTime(TimeOnly.MaxValue), IranClock.Offset);
            query = query.Where(a => a.OccurredAt <= end);
        }
        return query;
    }
}

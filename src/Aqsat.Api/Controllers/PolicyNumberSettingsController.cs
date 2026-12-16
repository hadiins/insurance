using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Infrastructure.Numbering;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// docs/TASK-24-POLICY-NUMBER.md §7 — «تنظیمات ← کدهای بیمه‌نامه»: which numeric code (per the
/// currently-configured insurer) maps to which InsuranceLine, plus the tunable parts of the number
/// format itself. InsurerName/Pattern stay fixed to what PolicyNumberDefaultsSeeder seeds — only
/// LineCodeLength/AgencyCodeLength/YearDigits/SerialLength/Separator/IsStrict are agency-editable.
///
/// A line may hold several codes (ثالث usually one, بدنه/آتش‌سوزی several coverage types), each with
/// an optional title, and exactly one of them is the line's default — the code the issuance form
/// preselects.
/// </summary>
[ApiController]
[Route("api/settings/policy-number")]
public sealed class PolicyNumberSettingsController(AppDbContext dbContext, ICurrentUserContext currentUser) : ControllerBase
{
    [HttpGet("line-codes")]
    [Authorize(Policy = Permissions.PolicyReadOrSettingsWrite)]
    public async Task<ActionResult<IReadOnlyList<InsuranceLineCodeDto>>> LineCodes(CancellationToken ct)
    {
        await EnsureDefaultsAsync(ct);

        var codes = await dbContext.InsuranceLineCodes.AsNoTracking()
            .Include(c => c.InsuranceLine)
            .OrderBy(c => c.InsuranceLine.SortOrder)
            .ThenByDescending(c => c.IsDefault)
            .ThenBy(c => c.Code)
            .Select(c => new
            {
                c.Id,
                c.InsuranceLineId,
                LineName = c.InsuranceLine.NameFa,
                c.Code,
                c.Title,
                c.IsDefault,
                c.IsActive,
            })
            .ToListAsync(ct);

        var usage = await LoadUsageAsync(ct);

        return Ok(codes.Select(c => new InsuranceLineCodeDto(
            c.Id, c.InsuranceLineId, c.LineName, c.Code, c.Title, c.IsDefault, c.IsActive,
            usage.GetValueOrDefault(c.Code))).ToList());
    }

    [HttpPost("line-codes")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<InsuranceLineCodeDto>> CreateLineCode(CreateInsuranceLineCodeRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Code))
        {
            return ValidationProblem("کد الزامی است.");
        }

        var format = await EnsureDefaultsAsync(ct);
        var line = await dbContext.InsuranceLines.AsNoTracking().FirstOrDefaultAsync(l => l.Id == request.InsuranceLineId, ct);
        if (line is null)
        {
            return ValidationProblem("رشتهٔ بیمه یافت نشد.");
        }

        var code = request.Code.Trim();
        var codeError = ValidateCode(format, code);
        if (codeError is not null)
        {
            return ValidationProblem(codeError);
        }

        var duplicateCode = await dbContext.InsuranceLineCodes.AsNoTracking()
            .AnyAsync(c => c.InsurerName == format.InsurerName && c.Code == code, ct);
        if (duplicateCode)
        {
            return ValidationProblem($"کد «{code}» قبلاً ثبت شده است.");
        }

        // The very first code of a line has to be its default, otherwise nothing would anchor the
        // issuance form's preselection; from then on the agency decides.
        var isFirstCodeOfLine = !await dbContext.InsuranceLineCodes.AsNoTracking()
            .AnyAsync(c => c.InsurerName == format.InsurerName && c.InsuranceLineId == request.InsuranceLineId, ct);
        var makeDefault = request.IsDefault || isFirstCodeOfLine;
        if (makeDefault)
        {
            // Cleared and saved before the insert on purpose: the filtered unique index allows only
            // one default per line and SQL Server checks it statement by statement, so demoting the
            // current default in the same batch as promoting the new row can fail on update order.
            await ClearDefaultAsync(request.InsuranceLineId, format.InsurerName, exceptId: null, ct);
            await dbContext.SaveChangesAsync(ct);
        }

        var entity = new InsuranceLineCode
        {
            AgencyId = currentUser.ActiveOrganizationId,
            InsuranceLineId = request.InsuranceLineId,
            InsurerName = format.InsurerName,
            Code = code,
            Title = NormalizeTitle(request.Title),
            IsDefault = makeDefault,
            IsActive = true,
        };
        dbContext.InsuranceLineCodes.Add(entity);
        await dbContext.SaveChangesAsync(ct);

        return Ok(new InsuranceLineCodeDto(
            entity.Id, entity.InsuranceLineId, line.NameFa, entity.Code, entity.Title,
            entity.IsDefault, entity.IsActive, UsageCount: 0));
    }

    [HttpPut("line-codes/{id:guid}")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<InsuranceLineCodeDto>> UpdateLineCode(Guid id, UpdateInsuranceLineCodeRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Code))
        {
            return ValidationProblem("کد الزامی است.");
        }

        var entity = await dbContext.InsuranceLineCodes.Include(c => c.InsuranceLine).FirstOrDefaultAsync(c => c.Id == id, ct);
        if (entity is null)
        {
            return NotFound();
        }

        var code = request.Code.Trim();
        var format = await dbContext.PolicyNumberFormats.AsNoTracking().FirstAsync(f => f.IsActive, ct);
        var codeError = ValidateCode(format, code);
        if (codeError is not null)
        {
            return ValidationProblem(codeError);
        }

        var duplicateCode = await dbContext.InsuranceLineCodes.AsNoTracking()
            .AnyAsync(c => c.Id != id && c.InsurerName == entity.InsurerName && c.Code == code, ct);
        if (duplicateCode)
        {
            return ValidationProblem($"کد «{code}» قبلاً ثبت شده است.");
        }

        if (request.IsDefault && !entity.IsDefault)
        {
            // Same two-step as CreateLineCode: demote the old default in its own SaveChanges so the
            // unique filtered index never sees two defaults at once, whatever order EF batches in.
            await ClearDefaultAsync(entity.InsuranceLineId, entity.InsurerName, exceptId: entity.Id, ct);
            await dbContext.SaveChangesAsync(ct);
        }

        // Changing the code of a row that history already refers to keeps those policies on the old
        // value (PnLineCode is a snapshot) — the UI warns about it; nothing to block here.
        entity.Code = code;
        entity.Title = NormalizeTitle(request.Title);
        entity.IsActive = request.IsActive;
        entity.IsDefault = request.IsDefault;
        await dbContext.SaveChangesAsync(ct);

        var usage = await LoadUsageAsync(ct);
        return Ok(new InsuranceLineCodeDto(
            entity.Id, entity.InsuranceLineId, entity.InsuranceLine.NameFa, entity.Code, entity.Title,
            entity.IsDefault, entity.IsActive, usage.GetValueOrDefault(entity.Code)));
    }

    [HttpDelete("line-codes/{id:guid}")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult> DeleteLineCode(Guid id, CancellationToken ct)
    {
        var entity = await dbContext.InsuranceLineCodes.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (entity is null)
        {
            return NotFound();
        }

        // Deleting a code that issued policies still carry would silently lose the mapping from
        // those numbers back to a line name; disabling it keeps the history readable and hides it
        // from the issuance form.
        var usage = await LoadUsageAsync(ct);
        var usedCount = usage.GetValueOrDefault(entity.Code);
        if (usedCount > 0)
        {
            return Conflict(new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = $"این کد در {usedCount} بیمه‌نامه استفاده شده است؛ به‌جای حذف آن را غیرفعال کنید.",
            });
        }

        entity.IsDeleted = true;
        entity.DeletedAt = DateTimeOffset.UtcNow;
        entity.IsDefault = false;
        // Saved before the successor is promoted: two defaults on one line would trip the filtered
        // unique index if EF batched both updates in the wrong order.
        await dbContext.SaveChangesAsync(ct);

        if (!await dbContext.InsuranceLineCodes.AnyAsync(
                c => c.Id != entity.Id && c.InsurerName == entity.InsurerName
                     && c.InsuranceLineId == entity.InsuranceLineId && c.IsDefault && c.IsActive, ct))
        {
            var successor = await dbContext.InsuranceLineCodes
                .Where(c => c.Id != entity.Id && c.InsurerName == entity.InsurerName
                            && c.InsuranceLineId == entity.InsuranceLineId && c.IsActive)
                .OrderBy(c => c.Code)
                .FirstOrDefaultAsync(ct);
            if (successor is not null)
            {
                successor.IsDefault = true;
                await dbContext.SaveChangesAsync(ct);
            }
        }

        return NoContent();
    }

    [HttpGet("format")]
    [Authorize(Policy = Permissions.PolicyReadOrSettingsWrite)]
    public async Task<ActionResult<PolicyNumberFormatDto>> GetFormat(CancellationToken ct)
    {
        var format = await EnsureDefaultsAsync(ct);
        return Ok(ToDto(format));
    }

    [HttpPut("format")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<PolicyNumberFormatDto>> UpdateFormat(UpdatePolicyNumberFormatRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Separator))
        {
            return ValidationProblem("جداکننده الزامی است.");
        }

        if (request.LineCodeLength <= 0 || request.AgencyCodeLength <= 0 || request.SerialLength <= 0
            || (request.YearDigits != 3 && request.YearDigits != 4))
        {
            return ValidationProblem("طول‌ها باید مثبت باشند و رقم سال باید ۳ یا ۴ باشد.");
        }

        await PolicyNumberDefaultsSeeder.EnsureAgencyDefaultsAsync(dbContext, currentUser.ActiveOrganizationId, ct);
        var format = await dbContext.PolicyNumberFormats.FirstAsync(f => f.IsActive, ct);

        format.Separator = request.Separator.Trim();
        format.LineCodeLength = request.LineCodeLength;
        format.AgencyCodeLength = request.AgencyCodeLength;
        format.YearDigits = request.YearDigits;
        format.SerialLength = request.SerialLength;
        format.IsStrict = request.IsStrict;
        await dbContext.SaveChangesAsync(ct);

        return Ok(ToDto(format));
    }

    private async Task<PolicyNumberFormat> EnsureDefaultsAsync(CancellationToken ct)
    {
        await PolicyNumberDefaultsSeeder.EnsureAgencyDefaultsAsync(dbContext, currentUser.ActiveOrganizationId, ct);
        return await dbContext.PolicyNumberFormats.FirstAsync(f => f.IsActive, ct);
    }

    /// <summary>How many live policies of this agency carry each code — one query per request instead
    /// of one per row (the list is small, but this is the hottest settings screen).</summary>
    private async Task<Dictionary<string, int>> LoadUsageAsync(CancellationToken ct)
    {
        var rows = await dbContext.Policies.AsNoTracking()
            .Where(p => p.PnLineCode != null)
            .GroupBy(p => p.PnLineCode!)
            .Select(g => new { Code = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Code, r => r.Count);
    }

    private async Task ClearDefaultAsync(Guid insuranceLineId, string insurerName, Guid? exceptId, CancellationToken ct)
    {
        var current = await dbContext.InsuranceLineCodes
            .Where(c => c.InsurerName == insurerName && c.InsuranceLineId == insuranceLineId && c.IsDefault
                        && (exceptId == null || c.Id != exceptId))
            .ToListAsync(ct);
        foreach (var row in current)
        {
            row.IsDefault = false;
        }
    }

    /// <summary>Codes are numeric on the insurer's side; the length is only enforced when the agency
    /// switched on strict validation (PolicyNumberFormat.IsStrict), because insurers do use a few
    /// shorter/longer codes and a hard rule would leave the settings page unusable.</summary>
    private static string? ValidateCode(PolicyNumberFormat format, string code)
    {
        if (code.Length > 10)
        {
            return "کد رشته نمی‌تواند بیش از ۱۰ رقم باشد.";
        }

        if (!code.All(ch => ch is >= '0' and <= '9'))
        {
            return "کد رشته فقط می‌تواند شامل رقم باشد.";
        }

        if (format.IsStrict && code.Length != format.LineCodeLength)
        {
            return $"با اعتبارسنجی سخت‌گیرانه، طول کد رشته باید {format.LineCodeLength} رقم باشد.";
        }

        return null;
    }

    private static string? NormalizeTitle(string? title)
        => string.IsNullOrWhiteSpace(title) ? null : title.Trim();

    private static PolicyNumberFormatDto ToDto(PolicyNumberFormat f) => new(
        f.Id, f.InsurerName, f.Pattern, f.Separator, f.LineCodeLength, f.AgencyCodeLength, f.YearDigits, f.SerialLength, f.IsStrict);

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });
}

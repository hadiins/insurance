using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// «گزارش پیش‌پرداخت‌ها» — the promised-date view of down payments (owner decision 2026-11-02).
/// Every policy that carries a DownPaymentDueDate with its receipt state: outstanding promises
/// (معوق) first, worst (oldest promised date) first, then the received ones. Same single-source
/// received test as PoliciesController.FinalizationReadinessErrorAsync and
/// TodayController.BuildDeferredDownPaymentsAsync — the three must stay aligned. RLS confines
/// rows to the caller's agency; a cancelled policy's promise is dead and never listed.
/// </summary>
[ApiController]
[Route("api/reports/deferred-down-payments")]
[Authorize(Policy = Permissions.FinanceRead)]
public sealed class DeferredDownPaymentsController(AppDbContext dbContext, TimeProvider timeProvider) : ControllerBase
{
    private const int MaxRows = 1000;

    [HttpGet]
    public async Task<ActionResult<DeferredDownPaymentReportDto>> Get(CancellationToken ct)
    {
        var today = IranClock.Today(timeProvider);

        var receivedPolicyIds = dbContext.Payments.AsNoTracking()
            .Where(p => p.Method == WellKnownPaymentMethods.DownPayment && !p.IsDeleted)
            .Select(p => p.InstallmentIdHint);

        var rows = await dbContext.Policies.AsNoTracking()
            .Where(p => !p.IsDeleted
                && p.Status != PolicyStatus.Cancelled
                && p.DownPayment > 0
                && p.DownPaymentDueDate != null)
            .OrderBy(p => receivedPolicyIds.Contains(p.Id)) // outstanding first
            .ThenBy(p => p.DownPaymentDueDate)              // oldest promise first
            .Select(p => new DeferredDownPaymentRowDto(
                p.Id,
                p.PolicyNumber,
                p.Customer.FullName,
                p.Customer.Mobile,
                p.DownPayment,
                p.DownPaymentDueDate!.Value,
                receivedPolicyIds.Contains(p.Id),
                !receivedPolicyIds.Contains(p.Id) && p.DownPaymentDueDate!.Value < today))
            .Take(MaxRows)
            .ToListAsync(ct);

        return Ok(new DeferredDownPaymentReportDto(
            rows.Count,
            rows.Count(r => !r.Received),
            rows.Count(r => r.Overdue),
            rows.Where(r => !r.Received).Sum(r => r.Amount),
            rows.Where(r => r.Overdue).Sum(r => r.Amount),
            rows));
    }

    [HttpGet("export")]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        var result = await Get(ct);
        if (result.Result is not OkObjectResult ok || ok.Value is not DeferredDownPaymentReportDto dto)
        {
            return StatusCode(StatusCodes.Status500InternalServerError);
        }

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("پیش‌پرداخت‌ها");
        sheet.RightToLeft = true;
        sheet.Cell(1, 1).Value = "بیمه‌نامه";
        sheet.Cell(1, 2).Value = "مشتری";
        sheet.Cell(1, 3).Value = "موبایل";
        sheet.Cell(1, 4).Value = "مبلغ (تومان)";
        sheet.Cell(1, 5).Value = "تاریخ تعهد";
        sheet.Cell(1, 6).Value = "وضعیت";
        for (var i = 0; i < dto.Rows.Count; i++)
        {
            var r = dto.Rows[i];
            sheet.Cell(i + 2, 1).Value = r.PolicyNumber;
            sheet.Cell(i + 2, 2).Value = r.CustomerFullName;
            sheet.Cell(i + 2, 3).Value = r.CustomerMobile ?? "";
            sheet.Cell(i + 2, 4).Value = r.Amount;
            sheet.Cell(i + 2, 5).Value = r.DueDate.ToString("yyyy-MM-dd");
            sheet.Cell(i + 2, 6).Value = r.Received ? "دریافت‌شده" : r.Overdue ? "گذشته از موعد" : "معوق";
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return File(
            stream.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"deferred-down-payments-{DateTime.UtcNow:yyyyMMdd}.xlsx");
    }
}

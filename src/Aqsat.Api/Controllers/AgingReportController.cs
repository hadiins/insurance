using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Application.Reports;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// «گزارش سنی معوقات» — the standard collections tool: every customer's open installments bucketed
/// by days past due (جاری / ۱-۳۰ / ۳۱-۶۰ / ۶۰+). Buckets hold the remaining Balance, never the
/// original Amount. "P&amp;L is not accounting" (CLAUDE.md): pure arithmetic over Installment rows
/// the system already holds, nothing new is recorded.
/// </summary>
[ApiController]
[Route("api/reports/aging")]
[Authorize(Policy = Permissions.FinanceRead)]
public sealed class AgingReportController(AppDbContext dbContext, TimeProvider timeProvider, ICurrentUserContext currentUser) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<AgingReportDto>> Get([FromQuery] string? bucket, CancellationToken ct) =>
        Ok(await ComputeAsync(bucket, ct));

    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] string? bucket, CancellationToken ct)
    {
        var dto = await ComputeAsync(bucket, ct);

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("سنی معوقات");
        sheet.RightToLeft = true;
        sheet.Cell(1, 1).Value = "مشتری";
        sheet.Cell(1, 2).Value = "موبایل";
        sheet.Cell(1, 3).Value = "تعداد قسط باز";
        sheet.Cell(1, 4).Value = "جاری";
        sheet.Cell(1, 5).Value = "۱ تا ۳۰ روز";
        sheet.Cell(1, 6).Value = "۳۱ تا ۶۰ روز";
        sheet.Cell(1, 7).Value = "بیش از ۶۰ روز";
        sheet.Cell(1, 8).Value = "جمع بدهی";
        sheet.Cell(1, 9).Value = "ذخیره‌شده";
        sheet.Cell(1, 10).Value = "ماندهٔ تأمین‌نشده";
        sheet.Cell(1, 11).Value = "مطالبات ابطال";
        for (var i = 0; i < dto.Rows.Count; i++)
        {
            var r = dto.Rows[i];
            sheet.Cell(i + 2, 1).Value = r.CustomerFullName;
            sheet.Cell(i + 2, 2).Value = r.CustomerMobile;
            sheet.Cell(i + 2, 3).Value = r.OpenCount;
            sheet.Cell(i + 2, 4).Value = r.CurrentAmount;
            sheet.Cell(i + 2, 5).Value = r.Overdue1To30;
            sheet.Cell(i + 2, 6).Value = r.Overdue31To60;
            sheet.Cell(i + 2, 7).Value = r.Overdue60Plus;
            sheet.Cell(i + 2, 8).Value = r.TotalOpen;
            sheet.Cell(i + 2, 9).Value = r.ProvisionedAmount;
            sheet.Cell(i + 2, 10).Value = r.TotalOpen - r.ProvisionedAmount;
            sheet.Cell(i + 2, 11).Value = r.ReceivableOpen;
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return File(
            stream.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"aging-{IranClock.Today(timeProvider):yyyyMMdd}.xlsx");
    }

    private async Task<AgingReportDto> ComputeAsync(string? bucket, CancellationToken ct)
    {
        var today = IranClock.Today(timeProvider);

        var openInstallments = await dbContext.Installments
            .AsNoTracking()
            // Balance is [NotMapped] (Amount − PaidAmount), so the open test is spelled out —
            // EF cannot translate the computed property.
            .Where(i => i.Status != InstallmentStatus.Settled && i.Amount - i.PaidAmount > 0)
            .Where(i => i.Policy.Status != PolicyStatus.Cancelled)
            .Select(i => new
            {
                i.Id,
                i.Policy.CustomerId,
                i.Policy.Customer.FullName,
                i.Policy.Customer.Mobile,
                i.DueDate,
                i.SettlementDeadline,
                i.Amount,
                Balance = i.Amount - i.PaidAmount,
            })
            .ToListAsync(ct);

        var installmentIds = openInstallments.Select(i => i.Id).ToList();
        var allocations = await dbContext.PaymentAllocations
            .AsNoTracking()
            .Where(a => installmentIds.Contains(a.InstallmentId) && !a.Payment.IsDeleted)
            .Select(a => new { a.InstallmentId, a.Amount, a.Payment.PaidOn })
            .ToListAsync(ct);
        var allocationsByInstallment = allocations
            .GroupBy(a => a.InstallmentId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<(DateOnly PaidOn, decimal Amount)>)g
                    .Select(a => (a.PaidOn, a.Amount))
                    .ToList());

        // The aging report must reconcile with the P&L: the provisioned (ذخیره‌شده) part of every
        // open balance is exactly the ladder's cumulative expense at today, from the same calculator,
        // so «جمع بدهی − ذخیره‌شده» equals the unreconciled receivable.
        var allowanceLadder = (await dbContext.AllowanceTiers
            .AsNoTracking()
            .Select(t => new { t.MinDaysOverdue, t.Percent, t.EffectiveFrom })
            .ToListAsync(ct))
            .Select(t => new AllowanceTierStep(t.MinDaysOverdue, t.Percent, t.EffectiveFrom))
            .ToList();
        var orgSettings = await dbContext.OrgSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.OrganizationId == currentUser.ActiveOrganizationId, ct);
        var thresholdDays = orgSettings?.DefaultWriteOffDays ?? 30;
        var provisioned = openInstallments.ToDictionary(
            i => i.Id,
            i => AllowanceCalculator.RecognizedAt(
                i.SettlementDeadline, i.Amount, allocationsByInstallment.GetValueOrDefault(i.Id) ?? [],
                thresholdDays, allowanceLadder, today));

        // مطالبه از مشتری — open cancellation debts (including partially received ones; the claim
        // stays owed until fully settled, rule 21) join the same aging buckets so a debtor whose
        // policy was cancelled for non-payment is still listed. They carry no allowance provision
        // (the P&L allowance covers installments only), so ProvisionedAmount stays zero for them.
        var openReceivables = await dbContext.CustomerReceivables.AsNoTracking()
            .Where(r => r.Status == CustomerReceivableStatus.Open || r.Status == CustomerReceivableStatus.PartiallyPaid)
            .Select(r => new
            {
                r.CustomerId,
                r.Customer.FullName,
                r.Customer.Mobile,
                r.IssuedOn,
                Remaining = r.Amount - r.PaidAmount,
            })
            .ToListAsync(ct);

        // Receivables join the money buckets but are not installments: OpenCount and
        // OldestOverdueDueDate stay installment-only so the «تعداد قسط باز» column and the
        // oldest-installment date keep their meaning.
        var debtItems = openInstallments
            .Select(i => new AgingDebtItem(
                i.CustomerId, i.FullName, i.Mobile, i.DueDate, i.Balance, provisioned[i.Id], 0m, IsInstallment: true))
            .Concat(openReceivables.Select(r => new AgingDebtItem(
                r.CustomerId, r.FullName, r.Mobile, r.IssuedOn, r.Remaining, 0m, r.Remaining, IsInstallment: false)))
            .ToList();

        var rows = debtItems
            .GroupBy(i => new { i.CustomerId, i.FullName, i.Mobile })
            .Select(g =>
            {
                var buckets = g.ToList();
                return new AgingReportRow(
                    g.Key.CustomerId,
                    g.Key.FullName,
                    g.Key.Mobile,
                    OpenCount: buckets.Count(i => i.IsInstallment),
                    CurrentAmount: buckets.Where(i => i.DueDate >= today).Sum(i => i.Balance),
                    Overdue1To30: buckets.Where(i => DaysOverdue(i.DueDate, today) is >= 1 and <= 30).Sum(i => i.Balance),
                    Overdue31To60: buckets.Where(i => DaysOverdue(i.DueDate, today) is >= 31 and <= 60).Sum(i => i.Balance),
                    Overdue60Plus: buckets.Where(i => DaysOverdue(i.DueDate, today) > 60).Sum(i => i.Balance),
                    TotalOpen: buckets.Sum(i => i.Balance),
                    OldestOverdueDueDate: buckets.Where(i => i.IsInstallment && i.DueDate < today).Select(i => (DateOnly?)i.DueDate).Min(),
                    ProvisionedAmount: buckets.Sum(i => i.Provisioned),
                    ReceivableOpen: buckets.Sum(i => i.ReceivableOpen));
            })
            // Worst debtors first: highest overdue total, then oldest due date as the tie-breaker.
            .OrderByDescending(r => r.Overdue1To30 + r.Overdue31To60 + r.Overdue60Plus)
            .ThenBy(r => r.OldestOverdueDueDate ?? DateOnly.MaxValue)
            .ToList();

        // Drill-down from a bucket card: totals stay agency-wide, only the customer list (and the
        // Excel export built from it) narrows to customers holding a balance in that bucket.
        var filtered = rows.Where(r => bucket switch
        {
            "current" => r.CurrentAmount > 0,
            "1-30" => r.Overdue1To30 > 0,
            "31-60" => r.Overdue31To60 > 0,
            "60+" => r.Overdue60Plus > 0,
            _ => true,
        }).ToList();

        return new AgingReportDto(
            rows.Sum(r => r.CurrentAmount),
            rows.Sum(r => r.Overdue1To30),
            rows.Sum(r => r.Overdue31To60),
            rows.Sum(r => r.Overdue60Plus),
            rows.Sum(r => r.TotalOpen),
            filtered,
            rows.Sum(r => r.ProvisionedAmount));
    }

    private static int DaysOverdue(DateOnly dueDate, DateOnly today) => today.DayNumber - dueDate.DayNumber;

    private sealed record AgingDebtItem(
        Guid CustomerId, string FullName, string? Mobile, DateOnly DueDate, decimal Balance,
        decimal Provisioned, decimal ReceivableOpen, bool IsInstallment);
}

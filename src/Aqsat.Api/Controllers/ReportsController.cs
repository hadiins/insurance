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
using System.Globalization;

namespace Aqsat.Api.Controllers;

/// <summary>
/// docs/TASKS.md Task 15 ⭐ — the feature agents ranked first. docs/PHASE-1-SPEC.md §3.6, verbatim:
/// درآمد (AgencyCommissionAmount + ServiceFee) − هزینه (marketer commission + default write-off).
/// "P&amp;L is not accounting" (CLAUDE.md) — no ledger, just arithmetic over data already in the
/// system. Accrual recognises income at issuance; cash recognises it at collection, prorated per
/// payment by how much of the policy's TotalReceivable that payment represents — the same
/// proportional-slicing idea CommissionGenerator already uses, applied to the other side of the ledger.
/// </summary>
[ApiController]
[Route("api/reports/pnl")]
[Authorize(Policy = Permissions.FinanceRead)]
public sealed class ReportsController(AppDbContext dbContext, ICurrentUserContext currentUser) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PnlResultDto>> Get(
        [FromQuery] DateOnly from, [FromQuery] DateOnly to, [FromQuery] string basis,
        [FromQuery] int? writeOffThresholdDays, CancellationToken ct)
    {
        if (to < from)
        {
            return ValidationProblem("بازهٔ تاریخ نامعتبر است.");
        }

        if (!Enum.TryParse<PnlBasis>(basis, ignoreCase: true, out var pnlBasis))
        {
            return ValidationProblem("مبنای محاسبه باید Accrual یا Cash باشد.");
        }

        var (totals, items) = await ComputeAsync(from, to, pnlBasis, writeOffThresholdDays, ct);

        return Ok(new PnlResultDto(
            totals.AgencyCommissionIncome, totals.ServiceFeeIncome, totals.MarketerCommissionExpense, totals.DefaultWriteOffExpense,
            totals.TotalIncome, totals.TotalExpense, totals.NetProfit,
            GroupBy(items, i => (i.InsuranceLineId?.ToString() ?? "none", i.LineLabel)),
            GroupBy(items, i => (i.MarketerId?.ToString() ?? "none", i.MarketerLabel)),
            GroupByJalaliMonth(items),
            totals.OperatingExpense,
            totals.MarketerCommissionPaid));
    }

    [HttpGet("export")]
    public async Task<IActionResult> Export(
        [FromQuery] DateOnly from, [FromQuery] DateOnly to, [FromQuery] string basis,
        [FromQuery] int? writeOffThresholdDays, CancellationToken ct)
    {
        if (to < from)
        {
            return ValidationProblem("بازهٔ تاریخ نامعتبر است.");
        }

        if (!Enum.TryParse<PnlBasis>(basis, ignoreCase: true, out var pnlBasis))
        {
            return ValidationProblem("مبنای محاسبه باید Accrual یا Cash باشد.");
        }

        var (totals, items) = await ComputeAsync(from, to, pnlBasis, writeOffThresholdDays, ct);

        using var workbook = new XLWorkbook();
        var summary = workbook.Worksheets.Add("سود و زیان");
        summary.RightToLeft = true;
        // The unit belongs in the sheet itself, not in its name: every amount below is in toman.
        // The header occupies row 1, so the first figure starts on row 2.
        summary.Cell(1, 1).Value = "سرفصل";
        summary.Cell(1, 2).Value = "مبلغ (تومان)";
        summary.Cell(1, 1).Style.Font.Bold = true;
        summary.Cell(1, 2).Style.Font.Bold = true;
        var row = 2;
        void WriteRow(string label, decimal amount)
        {
            summary.Cell(row, 1).Value = label;
            summary.Cell(row, 2).Value = amount;
            row++;
        }

        WriteRow("کارمزد از شرکت بیمه", totals.AgencyCommissionIncome);
        WriteRow("کارمزد خدمات", totals.ServiceFeeIncome);
        WriteRow("جمع درآمد", totals.TotalIncome);
        row++;
        WriteRow("پورسانت بازاریاب", totals.MarketerCommissionExpense);
        WriteRow("پورسانت پرداخت‌شدهٔ دوره", totals.MarketerCommissionPaid);
        WriteRow("سوخت نکول", totals.DefaultWriteOffExpense);
        WriteRow("هزینه‌های عملیاتی", totals.OperatingExpense);
        WriteRow("جمع هزینه", totals.TotalExpense);
        row++;
        WriteRow("سود خالص", totals.NetProfit);

        var byLine = workbook.Worksheets.Add("به‌تفکیک رشته");
        byLine.RightToLeft = true;
        WriteBreakdownSheet(byLine, GroupBy(items, i => (i.InsuranceLineId?.ToString() ?? "none", i.LineLabel)));

        var byMarketer = workbook.Worksheets.Add("به‌تفکیک بازاریاب");
        byMarketer.RightToLeft = true;
        WriteBreakdownSheet(byMarketer, GroupBy(items, i => (i.MarketerId?.ToString() ?? "none", i.MarketerLabel)));

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;
        return File(
            stream.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"pnl-{from:yyyyMMdd}-{to:yyyyMMdd}.xlsx");
    }

    private static void WriteBreakdownSheet(IXLWorksheet sheet, IReadOnlyList<PnlBreakdownRow> rows)
    {
        // CLAUDE.md money rules: a number without its unit is ambiguous (rials or toman?) — every
        // money column carries the currency, exactly as the on-screen tables do.
        sheet.Cell(1, 1).Value = "برچسب";
        sheet.Cell(1, 2).Value = "درآمد (تومان)";
        sheet.Cell(1, 3).Value = "هزینه (تومان)";
        sheet.Cell(1, 4).Value = "سود خالص (تومان)";
        for (var i = 0; i < rows.Count; i++)
        {
            sheet.Cell(i + 2, 1).Value = rows[i].GroupLabel;
            sheet.Cell(i + 2, 2).Value = rows[i].TotalIncome;
            sheet.Cell(i + 2, 3).Value = rows[i].TotalExpense;
            sheet.Cell(i + 2, 4).Value = rows[i].NetProfit;
        }
    }

    /// <summary>Cash-basis recognition is a ratio (paid / total receivable) times a stored amount,
    /// which lands on a repeating decimal — 1,196,999.9999999999999999999999 in the API response.
    /// Rounding at the line-item level, before any grouping or totalling, keeps every money value at
    /// two decimals AND keeps the rows adding up to the totals.</summary>
    private static decimal Money(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    private async Task<(PnlTotals Totals, List<LineItem> Items)> ComputeAsync(
        DateOnly from, DateOnly to, PnlBasis basis, int? writeOffThresholdDaysOverride, CancellationToken ct)
    {
        var items = new List<LineItem>();

        if (basis == PnlBasis.Accrual)
        {
            var policies = await dbContext.Policies
                .AsNoTracking()
                .Where(p => p.IssueDate >= from && p.IssueDate <= to)
                // A pending wizard row has not earned anything yet. Only Active/Settled policies
                // enter accrual; a later reject/cancel therefore cannot create a phantom P&L item.
                .Where(p => p.Status == PolicyStatus.Active || p.Status == PolicyStatus.Settled)
                .Include(p => p.InsuranceLine)
                .Include(p => p.Marketer)
                .ToListAsync(ct);

            items.AddRange(policies.Select(p => new LineItem(
                p.InsuranceLineId, p.InsuranceLine.NameFa, p.MarketerId, p.Marketer?.FullName ?? "بدون بازاریاب", p.IssueDate,
                new PnlTotals(p.AgencyCommissionAmount ?? 0, p.ServiceFee, 0, 0))));
        }
        else
        {
            var allocations = await dbContext.PaymentAllocations
                .AsNoTracking()
                .Where(a => a.Payment.PaidOn >= from && a.Payment.PaidOn <= to)
                // Soft-deleted allocations and payments (a reversal marks both) are already hidden
                // by the global query filter in AppDbContext.OnModelCreating — no IsDeleted test
                // here, or it would be dead code that no test could ever fail.
                .Where(a => a.Payment.EndorsementId == null && a.Installment.Policy.Status != PolicyStatus.Cancelled)
                .Include(a => a.Payment)
                .Include(a => a.Installment).ThenInclude(i => i.Policy).ThenInclude(p => p.InsuranceLine)
                .Include(a => a.Installment).ThenInclude(i => i.Policy).ThenInclude(p => p.Marketer)
                .ToListAsync(ct);

            items.AddRange(allocations.Select(a =>
            {
                var policy = a.Installment.Policy;
                var ratio = policy.TotalReceivable > 0 ? a.Amount / policy.TotalReceivable : 0;
                return new LineItem(
                    policy.InsuranceLineId, policy.InsuranceLine.NameFa, policy.MarketerId, policy.Marketer?.FullName ?? "بدون بازاریاب",
                    a.Payment.PaidOn, new PnlTotals(Money((policy.AgencyCommissionAmount ?? 0) * ratio), Money(policy.ServiceFee * ratio), 0, 0));
            }));

            // Policy-level receipts (down payments AND full payments on non-installment policies)
            // are recorded as their own Payment with no PaymentAllocation — they aren't collected
            // against any specific installment. Recognized here the same proportional way as an
            // installment payment, keyed off the policy the sentinel (InstallmentIdHint) points at.
            // Endorsement receipts (EndorsementId != null) are excluded: they collect against an
            // endorsement receivable, not premium income.
            var policyLevelPayments = await dbContext.Payments
                .AsNoTracking()
                .Where(p => p.PaidOn >= from && p.PaidOn <= to)
                .Where(p => p.EndorsementId == null)
                .Include(p => p.Allocations)
                .ToListAsync(ct);

            // Same reason: the global filter empties Allocations of its soft-deleted rows, so a
            // receipt whose allocation was deleted reads as bare here and takes the policy-level
            // path below instead of vanishing from income.
            var barePayments = policyLevelPayments.Where(p => p.Allocations.Count == 0).ToList();

            if (barePayments.Count > 0)
            {
                var policyIds = barePayments.Select(p => p.InstallmentIdHint).ToList();
                var policiesById = await dbContext.Policies
                    .AsNoTracking()
                    .Where(p => policyIds.Contains(p.Id) && p.Status != PolicyStatus.Cancelled)
                    .Include(p => p.InsuranceLine)
                    .Include(p => p.Marketer)
                    .ToDictionaryAsync(p => p.Id, ct);

                items.AddRange(barePayments
                    .Where(p => policiesById.ContainsKey(p.InstallmentIdHint))
                    .Select(p =>
                    {
                        var policy = policiesById[p.InstallmentIdHint];
                        var ratio = policy.TotalReceivable > 0 ? p.Amount / policy.TotalReceivable : 0;
                        return new LineItem(
                            policy.InsuranceLineId, policy.InsuranceLine.NameFa, policy.MarketerId, policy.Marketer?.FullName ?? "بدون بازاریاب",
                            p.PaidOn, new PnlTotals(Money((policy.AgencyCommissionAmount ?? 0) * ratio), Money(policy.ServiceFee * ratio), 0, 0));
                    }));
            }
        }

        var commissionEntries = await dbContext.CommissionEntries
            .AsNoTracking()
            .Where(c => (c.Status == CommissionStatus.Payable || c.Status == CommissionStatus.Paid)
                && c.EligibleAt != null && c.EligibleAt.Value.Date >= from.ToDateTime(TimeOnly.MinValue)
                && c.EligibleAt.Value.Date <= to.ToDateTime(TimeOnly.MinValue))
            // Same cancelled-policy exclusion as the income side — a cancelled policy must not
            // carry commission expense either, or the P&L nets to a phantom loss.
            .Where(c => c.Policy.Status != PolicyStatus.Cancelled)
            .Include(c => c.Policy).ThenInclude(p => p.InsuranceLine)
            .Include(c => c.Marketer)
            .ToListAsync(ct);

        items.AddRange(commissionEntries.Select(c => new LineItem(
            c.Policy.InsuranceLineId, c.Policy.InsuranceLine.NameFa, c.MarketerId, c.Marketer.FullName,
            DateOnly.FromDateTime(c.EligibleAt!.Value.Date), new PnlTotals(0, 0, c.Amount, 0))));

        // OrgSettings is not RLS-scoped (it has no AgencyId column — it's keyed on OrganizationId
        // directly), so an unfiltered query here would return an arbitrary agency's row.
        var orgSettings = await dbContext.OrgSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.OrganizationId == currentUser.ActiveOrganizationId, ct);
        var writeOffThresholdDays = writeOffThresholdDaysOverride ?? orgSettings?.DefaultWriteOffDays ?? 30;

        // «ذخیرهٔ پله‌ای» instead of a single write-off: each rung's slice is its own expense at
        // its own recognition date (deadline + that rung's days) and measures the balance
        // outstanding *then*, so a closed month never moves again and a payment made later in the
        // year never erases an expense that was already real. Both the recognition date and the
        // ladder version come from the calculator; no ladder configured means the classic single
        // 100% step, i.e. exactly the old numbers (AllowanceCalculator explains the rules).
        var allowanceLadder = (await dbContext.AllowanceTiers
            .AsNoTracking()
            .Select(t => new { t.MinDaysOverdue, t.Percent, t.EffectiveFrom })
            .ToListAsync(ct))
            .Select(t => new AllowanceTierStep(t.MinDaysOverdue, t.Percent, t.EffectiveFrom))
            .ToList();

        // A recognition date is at most `deadline + the largest rung` days away, so shifting the
        // period back by that many days keeps the filter a plain indexed range on
        // SettlementDeadline; the exact per-slice test happens in memory below.
        var largestRung = allowanceLadder.Count == 0
            ? writeOffThresholdDays
            : Math.Max(writeOffThresholdDays, allowanceLadder.Max(t => t.MinDaysOverdue));
        var allowanceDeadlineFrom = from.AddDays(-largestRung);

        var allowanceInstallments = await dbContext.Installments
            .AsNoTracking()
            .Where(i => i.SettlementDeadline >= allowanceDeadlineFrom && i.SettlementDeadline <= to)
            .Where(i => i.Policy.Status != PolicyStatus.Cancelled)
            .Include(i => i.Policy).ThenInclude(p => p.InsuranceLine)
            .Include(i => i.Policy).ThenInclude(p => p.Marketer)
            .ToListAsync(ct);

        var allowanceInstallmentIds = allowanceInstallments.Select(i => i.Id).ToList();
        var allowanceAllocations = await dbContext.PaymentAllocations
            .AsNoTracking()
            // No IsDeleted test: a reversal soft-deletes the allocation together with its payment,
            // and the global query filter already hides soft-deleted allocations — same reasoning
            // as the cash-basis query above.
            .Where(a => allowanceInstallmentIds.Contains(a.InstallmentId))
            .Select(a => new { a.InstallmentId, a.Amount, a.Payment.PaidOn })
            .ToListAsync(ct);
        var allocationsByInstallment = allowanceAllocations
            .GroupBy(a => a.InstallmentId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<(DateOnly PaidOn, decimal Amount)>)g
                    .Select(a => (a.PaidOn, a.Amount))
                    .ToList());

        foreach (var installment in allowanceInstallments)
        {
            var paid = allocationsByInstallment.GetValueOrDefault(installment.Id) ?? [];
            foreach (var (date, amount) in AllowanceCalculator.RecognizedIn(
                installment.SettlementDeadline, installment.Amount, paid, writeOffThresholdDays,
                allowanceLadder, from, to))
            {
                items.Add(new LineItem(
                    installment.Policy.InsuranceLineId, installment.Policy.InsuranceLine.NameFa,
                    installment.Policy.MarketerId, installment.Policy.Marketer?.FullName ?? "بدون بازاریاب",
                    date, new PnlTotals(0, 0, 0, amount)));
            }
        }

        // Stage 7/7 — the agency's own operating costs, a real third expense line (never derived,
        // unlike default write-off). Not tied to any InsuranceLine/Marketer, so both fall back to
        // the same "بدون ..." grouping the rest of this method already uses for unassigned rows.
        var expenses = await dbContext.Expenses
            .AsNoTracking()
            .Where(e => e.Date >= from && e.Date <= to)
            .ToListAsync(ct);

        items.AddRange(expenses.Select(e => new LineItem(
            null, "بدون رشته", null, "بدون بازاریاب", e.Date, new PnlTotals(0, 0, 0, 0, e.Amount))));

        // Informational, not an expense — the expense itself is already recognized at EligibleAt
        // above; this is the cash actually handed over (CommissionPayout) within the period, so the
        // two lines can legitimately differ when a batch is paid late/early.
        // Soft-deleted payouts are already excluded by the global IsDeleted query filter
        // (CommissionPayout : AgencyOwnedEntity : SoftDeletableEntity — AppDbContext.OnModelCreating).
        var payouts = await dbContext.CommissionPayouts
            .AsNoTracking()
            .Where(p => p.PaidOn >= from && p.PaidOn <= to)
            .ToListAsync(ct);

        items.AddRange(payouts.Select(p => new LineItem(
            null, "بدون رشته", null, "بدون بازاریاب", p.PaidOn, new PnlTotals(0, 0, 0, 0, 0, p.Amount))));

        var totals = items.Aggregate(default(PnlTotals), (acc, item) => acc + item.Totals);
        return (totals, items);
    }

    private static IReadOnlyList<PnlBreakdownRow> GroupBy(IEnumerable<LineItem> items, Func<LineItem, (string Key, string Label)> keySelector) =>
        items
            .GroupBy(keySelector)
            .Select(g =>
            {
                var totals = g.Aggregate(default(PnlTotals), (acc, item) => acc + item.Totals);
                return new PnlBreakdownRow(
                    g.Key.Key, g.Key.Label, totals.AgencyCommissionIncome, totals.ServiceFeeIncome,
                    totals.MarketerCommissionExpense, totals.DefaultWriteOffExpense, totals.TotalIncome, totals.TotalExpense, totals.NetProfit,
                    totals.OperatingExpense);
            })
            .OrderByDescending(r => r.NetProfit)
            .ToList();

    private static readonly string[] JalaliMonthNames =
        ["فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"];
    private static readonly PersianCalendar Persian = new();

    /// <summary>Monthly trend bucketed by Jalali months, in chronological order (a trend chart must
    /// not arrive sorted by profit), with gap months between the first and last active month filled
    /// with zeros so a quiet month reads as zero, not as missing data.</summary>
    private static IReadOnlyList<PnlBreakdownRow> GroupByJalaliMonth(List<LineItem> items)
    {
        var buckets = new Dictionary<int, PnlTotals>();
        foreach (var item in items)
        {
            var date = item.EventDate.ToDateTime(TimeOnly.MinValue);
            var key = Persian.GetYear(date) * 12 + Persian.GetMonth(date) - 1;
            buckets[key] = buckets.TryGetValue(key, out var existing) ? existing + item.Totals : item.Totals;
        }
        if (buckets.Count == 0)
        {
            return [];
        }

        var rows = new List<PnlBreakdownRow>();
        for (var key = buckets.Keys.Min(); key <= buckets.Keys.Max(); key++)
        {
            var totals = buckets.TryGetValue(key, out var bucket) ? bucket : default;
            rows.Add(new PnlBreakdownRow(
                key.ToString(), $"{JalaliMonthNames[key % 12]} {key / 12}", totals.AgencyCommissionIncome, totals.ServiceFeeIncome,
                totals.MarketerCommissionExpense, totals.DefaultWriteOffExpense, totals.TotalIncome, totals.TotalExpense, totals.NetProfit,
                totals.OperatingExpense));
        }
        return rows;
    }

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });

    private sealed record LineItem(Guid? InsuranceLineId, string LineLabel, Guid? MarketerId, string MarketerLabel, DateOnly EventDate, PnlTotals Totals);
}

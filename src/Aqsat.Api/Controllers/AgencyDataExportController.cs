using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Api.Controllers;

/// <summary>
/// «خروجی کامل دادههای آژانس» — a zip with one JSON file per business table, for backup or
/// migration. Every set here is agency-owned, so the context's tenant query filters already scope
/// it to the active agency. Platform tables, users/roles, tokens and telemetry are deliberately
/// left out. No navigation properties are loaded, so each file holds flat rows with foreign-key ids.
/// </summary>
[ApiController]
[Route("api/settings/data-export")]
[Authorize(Policy = Permissions.SettingsWrite)]
public sealed class AgencyDataExportController(AppDbContext dbContext, TimeProvider timeProvider) : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [HttpGet]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            async Task Add<T>(string name, IQueryable<T> set) where T : class
            {
                var rows = await set.AsNoTracking().ToListAsync(ct);
                var entry = zip.CreateEntry($"{name}.json", CompressionLevel.Optimal);
                await using var stream = entry.Open();
                await JsonSerializer.SerializeAsync(stream, rows, Json, ct);
            }

            await Add("customers", dbContext.Customers);
            await Add("vehicles", dbContext.Vehicles);
            await Add("property-subjects", dbContext.PropertySubjects);
            await Add("policies", dbContext.Policies);
            await Add("installments", dbContext.Installments);
            await Add("endorsements", dbContext.Endorsements);
            await Add("payments", dbContext.Payments);
            await Add("payment-allocations", dbContext.PaymentAllocations);
            await Add("payment-cheques", dbContext.PaymentCheques);
            await Add("collaterals", dbContext.Collaterals);
            await Add("cash-boxes", dbContext.CashBoxes);
            await Add("bank-accounts", dbContext.BankAccounts);
            await Add("fund-transfers", dbContext.FundTransfers);
            await Add("expense-categories", dbContext.ExpenseCategories);
            await Add("expenses", dbContext.Expenses);
            await Add("insurer-remittances", dbContext.InsurerRemittances);
            await Add("insurer-remittance-lines", dbContext.InsurerRemittanceLines);
            await Add("marketers", dbContext.Marketers);
            await Add("marketer-rates", dbContext.MarketerRates);
            await Add("commission-entries", dbContext.CommissionEntries);
            await Add("commission-payouts", dbContext.CommissionPayouts);
            await Add("agency-commission-rates", dbContext.AgencyCommissionRates);
            await Add("vat-rates", dbContext.VatRates);
            await Add("collection-contacts", dbContext.CollectionContacts);
            await Add("renewal-watches", dbContext.RenewalWatches);
            await Add("reminder-logs", dbContext.ReminderLogs);
            await Add("sms-templates", dbContext.SmsTemplates);
            await Add("audit-log", dbContext.AuditEntries);
        }

        var stamp = timeProvider.GetUtcNow().ToOffset(IranClock.Offset).ToString("yyyyMMdd-HHmm");
        return File(buffer.ToArray(), "application/zip", $"agency-export-{stamp}.zip");
    }
}

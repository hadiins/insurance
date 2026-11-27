using Aqsat.Application.Common;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Api.Controllers;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Reports;

/// <summary>Smoke coverage for the 1.17.19–1.17.29 endpoints: cash-flow forecast, KPI dashboard,
/// audit-log filters/export, agency data export, and the per-insurer next due date (which must
/// follow the agency's InsurerRemittanceDays setting).</summary>
[Collection("WebApplicationFactory")]
public class NewReportsEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public NewReportsEndpointTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
    }

    private async Task<(HttpClient Client, Guid AgencyId, AppDbContext Db)> SetUpAsync()
    {
        var db = TestDbContextFactory.Create();
        var fixture = await DevSeeder.SeedAuthFixtureAsync(db);
        await InsuranceLineSeeder.EnsureSeededAsync(db);
        var client = _factory.CreateClient();
        var login = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());
        AgencyContext.Current = fixture.AgencyAId;
        return (client, fixture.AgencyAId, db);
    }

    /// <summary>One policy with a single installment, paid in full today — so it is settled and
    /// pending remittance to the insurer.</summary>
    private static async Task<Guid> CreateSettledInstallmentAsync(HttpClient client, AppDbContext db, decimal amount, Guid agencyId)
    {
        // AgencyContext.Current is an AsyncLocal: a value set inside SetUpAsync does not flow back to
        // the caller, so it is set here, in the method that runs the RLS-scoped queries.
        AgencyContext.Current = agencyId;
        var lineId = await db.InsuranceLines.Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();
        var today = IranClock.Today();
        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-NEW-{Guid.NewGuid():N}"[..16], lineId, null, "مشتری گزارش جدید", null, null,
            Vehicle: new VehicleInput("۴۴ه۴۴۴", null, null, null, null, null), Property: null,
            today, today, today.AddYears(1), amount, 0m, null, null, false));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();
        (await client.PostAsJsonAsync($"/api/policies/{policy!.PolicyId}/schedule", new ScheduleRequest(0m, 1))).EnsureSuccessStatusCode();
        // A fresh context: the agency session context is applied when a connection opens, and the
        // setup context's connection was opened before AgencyContext.Current was set.
        await using var scoped = TestDbContextFactory.Create();
        var installmentId = await scoped.Installments.Where(i => i.PolicyId == policy.PolicyId).Select(i => i.Id).FirstAsync();
        (await client.PostAsJsonAsync("/api/payments", new RecordPaymentRequest(installmentId, amount, today, "نقدی", null))).EnsureSuccessStatusCode();
        return installmentId;
    }

    [Fact]
    public async Task Forecast_reports_weekly_buckets_and_clamps_the_window()
    {
        var (client, agencyId, db) = await SetUpAsync();
        await using var _ = db;

        var forecast = await client.GetFromJsonAsync<CashFlowForecastDto>("/api/cash-flow/forecast?days=500");
        Assert.NotNull(forecast);
        Assert.Equal(90, forecast!.To.DayNumber - forecast.From.DayNumber);
        Assert.NotEmpty(forecast.Weeks);
        Assert.All(forecast.Weeks, w => Assert.True(w.From <= w.To));
        Assert.True(forecast.InsurerPayable >= 0);
    }

    [Fact]
    public async Task Kpi_dashboard_counts_issued_policies_and_rejects_a_reversed_range()
    {
        var (client, agencyId, db) = await SetUpAsync();
        await using var _ = db;
        await CreateSettledInstallmentAsync(client, db, 1_500_000m, agencyId);

        var today = IranClock.Today();
        var kpi = await client.GetFromJsonAsync<KpiDashboardDto>($"/api/kpi?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}");
        Assert.NotNull(kpi);
        Assert.True(kpi!.PoliciesIssued >= 1);
        Assert.True(kpi.SalesTotal >= 1_500_000m);
        Assert.Contains(kpi.Marketers, m => m.PolicyCount >= 1);

        var reversed = await client.GetAsync($"/api/kpi?from={today:yyyy-MM-dd}&to={today.AddDays(-1):yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.BadRequest, reversed.StatusCode);
    }

    [Fact]
    public async Task Audit_log_filters_by_entity_type_and_exports_xlsx()
    {
        var (client, agencyId, db) = await SetUpAsync();
        await using var _ = db;
        await CreateSettledInstallmentAsync(client, db, 1_000_000m, agencyId);

        var all = await client.GetFromJsonAsync<List<AuditLogRowDto>>("/api/settings/audit-log");
        Assert.NotEmpty(all!);
        var type = all![0].EntityType;

        var filtered = await client.GetFromJsonAsync<List<AuditLogRowDto>>($"/api/settings/audit-log?entityType={Uri.EscapeDataString(type)}");
        Assert.NotEmpty(filtered!);
        Assert.All(filtered!, r => Assert.Equal(type, r.EntityType));

        var export = await client.GetAsync($"/api/settings/audit-log/export?entityType={Uri.EscapeDataString(type)}");
        export.EnsureSuccessStatusCode();
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", export.Content.Headers.ContentType?.MediaType);
        var bytes = await export.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 4 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K');
    }

    [Fact]
    public async Task Agency_data_export_is_a_zip_of_json_tables()
    {
        var (client, agencyId, db) = await SetUpAsync();
        await using var _ = db;
        await CreateSettledInstallmentAsync(client, db, 1_000_000m, agencyId);

        var response = await client.GetAsync("/api/settings/data-export");
        response.EnsureSuccessStatusCode();
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("policies.json", names);
        Assert.Contains("installments.json", names);
        Assert.Contains("payments.json", names);

        using var reader = new StreamReader(zip.GetEntry("policies.json")!.Open());
        var json = await reader.ReadToEndAsync();
        Assert.StartsWith("[", json.TrimStart());
        Assert.Contains("POL-NEW-", json);
    }

    [Fact]
    public async Task Next_due_date_follows_the_agency_remittance_window_setting()
    {
        var (client, agencyId, db) = await SetUpAsync();
        await using var _ = db;
        await CreateSettledInstallmentAsync(client, db, 1_200_000m, agencyId);
        var today = IranClock.Today();

        var settings = await client.GetFromJsonAsync<AgencySettingsDto>("/api/settings/agency");
        Assert.NotNull(settings);

        var update = new UpdateAgencySettingsRequest(
            settings!.Name, settings.City, settings.InsurerName,
            settings.SettlementDeadlineDays, settings.LockScope, settings.ShiftOnHoliday,
            settings.MaxInstallments, settings.ReminderDaysBefore, settings.MaxOpenTabs,
            settings.DefaultServiceFee, settings.ServiceFeeMode, settings.DefaultWriteOffDays, settings.RenewalAutoWatchLeadDays,
            MonthlyCollectionGoal: settings.MonthlyCollectionGoal, InsurerRemittanceDays: 15);
        (await client.PutAsJsonAsync("/api/settings/agency", update)).EnsureSuccessStatusCode();

        var saved = await client.GetFromJsonAsync<AgencySettingsDto>("/api/settings/agency");
        Assert.Equal(15, saved!.InsurerRemittanceDays);

        var rows = await client.GetFromJsonAsync<List<InsurerLiabilityRow>>("/api/insurer-remittances/by-insurer");
        Assert.NotEmpty(rows!);
        Assert.All(rows!, r =>
        {
            Assert.NotNull(r.OldestCollectedOn);
            Assert.Equal(r.OldestCollectedOn!.Value.AddDays(15), r.NextDueDate);
        });

        var invalid = await client.PutAsJsonAsync("/api/settings/agency", update with { InsurerRemittanceDays = 0 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.True(today <= rows!.Min(r => r.NextDueDate!.Value));
    }
}

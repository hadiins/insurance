using Aqsat.Application.Common;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Reports;

/// <summary>
/// Task 15's own check (docs/TASKS.md): hand-compute one month from seed data and match it to the
/// rial; flip accrual to cash and the numbers change coherently, both defensible.
///
/// Worked example: NetPremium 10,000,000, ServiceFee 0, agency commission 10% (=1,000,000),
/// marketer rate 10% (totalCommission=1,000,000), down payment 2,000,000, 2 installments of
/// 4,000,000 each. Commission slices: down 200,000 (payable immediately), each installment 400,000
/// (pending until settled).
/// </summary>
[Collection(TestCollections.Api1)]
public class ProfitAndLossEndpointTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public ProfitAndLossEndpointTests(Api1Factory factory)
    {
        _factory = factory;
    }

    // DateOnly's default ToString/interpolation formats using CurrentCulture's calendar — on a
    // Persian-locale host (this app's actual deployment target) that renders Jalali digits, which
    // ASP.NET Core's [FromQuery] DateOnly binder does not parse back correctly. Query strings must
    // always be built with an explicit invariant format, matching what the real frontend's
    // <input type="date"> already sends.
    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Accrual_and_cash_bases_both_hand_compute_to_the_rial_and_diverge_coherently_after_one_installment_settles()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var salisLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var today = IranClock.Today();

        var marketerResponse = await client.PostAsJsonAsync(
            "/api/marketers", new CreateMarketerRequest("بازاریاب سود و زیان", "09129990000", null, "Independent", null));
        marketerResponse.EnsureSuccessStatusCode();
        var marketer = await marketerResponse.Content.ReadFromJsonAsync<MarketerDto>();

        var rateResponse = await client.PostAsJsonAsync(
            $"/api/marketers/{marketer!.Id}/rates", new SetMarketerRateRequest(salisLineId, 10m, today.AddDays(-30)));
        rateResponse.EnsureSuccessStatusCode();

        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-PNL-{Guid.NewGuid():N}"[..16], salisLineId, null, "مشتری سود و زیان", null, null,
            Vehicle: new VehicleInput("۹۹ب۹۹۹", null, null, null, null, null),
            Property: null,
            today, today, today.AddYears(1),
            NetPremium: 10_000_000m, ServiceFee: 0m, MarketerId: marketer.Id, PreviousInsurer: null, IsRenewal: false,
            AgencyCommissionPercent: 10m));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        var scheduleResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy!.PolicyId}/schedule", new ScheduleRequest(2_000_000m, 2));
        scheduleResponse.EnsureSuccessStatusCode();
        var schedule = await scheduleResponse.Content.ReadFromJsonAsync<ScheduleResultDto>();

        // Collections-report fixture opts out of the production verification gate to isolate
        // due-date/payment classification; activate the finalized policy explicitly.
        AgencyContext.Current = fixture.AgencyAId;
        var reportPolicy = await seedContext.Policies.FirstAsync(p => p.Id == policy.PolicyId);
        reportPolicy.RequiresVerification = false;
        reportPolicy.Status = Aqsat.Domain.Enums.PolicyStatus.Active;
        await seedContext.SaveChangesAsync();

        // Stage 4/7 — scheduling alone no longer implies the down payment was collected; the
        // down-payment commission slice only flips Payable once this real receipt event fires.
        var receiveDownPaymentResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/receive-down-payment", new ReceiveDownPaymentRequest(today, null));
        receiveDownPaymentResponse.EnsureSuccessStatusCode();

        // --- Snapshot 1: right after schedule generation, only the down-payment slice is payable. ---
        var accrualBefore = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Accrual");
        Assert.NotNull(accrualBefore);
        Assert.Equal(1_000_000m, accrualBefore!.AgencyCommissionIncome);
        Assert.Equal(0m, accrualBefore.ServiceFeeIncome);
        Assert.Equal(1_000_000m, accrualBefore.TotalIncome);
        Assert.Equal(200_000m, accrualBefore.MarketerCommissionExpense);
        Assert.Equal(0m, accrualBefore.DefaultWriteOffExpense);
        Assert.Equal(200_000m, accrualBefore.TotalExpense);
        Assert.Equal(800_000m, accrualBefore.NetProfit);

        // --- Settle the first installment. ---
        AgencyContext.Current = fixture.AgencyAId;
        var firstInstallmentId = await seedContext.Installments
            .Where(i => i.PolicyId == policy.PolicyId && i.SeqNo == 1)
            .Select(i => i.Id)
            .FirstAsync();
        var paymentResponse = await client.PostAsJsonAsync("/api/payments", new RecordPaymentRequest(
            firstInstallmentId, 4_000_000m, today, "نقدی", null));
        paymentResponse.EnsureSuccessStatusCode();

        // --- Snapshot 2, accrual: full commission income was already recognised at issuance;
        // expense grows by the now-payable first-installment slice. ---
        var accrualAfter = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Accrual");
        Assert.Equal(1_000_000m, accrualAfter!.TotalIncome);
        Assert.Equal(600_000m, accrualAfter.TotalExpense);
        Assert.Equal(400_000m, accrualAfter.NetProfit);

        // --- Same snapshot, cash basis: income recognises the fraction of TotalReceivable actually
        // collected. The down payment is its own settled Payment (PoliciesController.
        // ReceiveDownPayment), recognised on `today` above — 2,000,000 / 10,000,000 =
        // 20% of the 1,000,000 commission = 200,000 — plus the first installment's
        // 4,000,000 / 10,000,000 = 40% = 400,000. Both land on `today` here, so cash income is
        // 600,000 total; expense is the same 600,000 as accrual, so the two bases coincide exactly
        // in this snapshot (they'd diverge if the down payment or installment fell outside the
        // query window).
        var cashAfter = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Cash");
        Assert.Equal(600_000m, cashAfter!.AgencyCommissionIncome);
        Assert.Equal(600_000m, cashAfter.TotalIncome);
        Assert.Equal(600_000m, cashAfter.TotalExpense);
        Assert.Equal(0m, cashAfter.NetProfit);

        // --- Breakdown by marketer sums back to the same total. ---
        Assert.Equal(accrualAfter.NetProfit, accrualAfter.ByMarketer.Sum(r => r.NetProfit));
        Assert.Contains(accrualAfter.ByMarketer, r => r.GroupLabel == "بازاریاب سود و زیان");
    }

    [Fact]
    public async Task ByMonth_groups_by_Jalali_month_in_chronological_order()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var salisLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var today = IranClock.Today();
        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-PNLM-{Guid.NewGuid():N}"[..16], salisLineId, null, "مشتری روند ماهانه", null, null,
            Vehicle: new VehicleInput("۹۹ب۹۹۸", null, null, null, null, null),
            Property: null,
            today, today, today.AddYears(1),
            NetPremium: 5_000_000m, ServiceFee: 0m, MarketerId: null, PreviousInsurer: null, IsRenewal: false,
            AgencyCommissionPercent: 10m));
        policyResponse.EnsureSuccessStatusCode();
        var monthlyPolicy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();
        AgencyContext.Current = fixture.AgencyAId;
        var monthlyRow = await seedContext.Policies.FirstAsync(p => p.Id == monthlyPolicy!.PolicyId);
        monthlyRow.Status = Aqsat.Domain.Enums.PolicyStatus.Active;
        await seedContext.SaveChangesAsync();

        var result = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today.AddMonths(-3))}&to={Iso(today)}&basis=Accrual");
        Assert.NotNull(result);

        var keys = result!.ByMonth.Select(r => int.Parse(r.GroupKey)).ToList();
        Assert.Equal(keys.OrderBy(k => k), keys);

        var pc = new PersianCalendar();
        var date = today.ToDateTime(TimeOnly.MinValue);
        var jalaliMonth = pc.GetMonth(date);
        var jalaliYear = pc.GetYear(date);
        Assert.Contains(result.ByMonth, r =>
            r.GroupKey == (jalaliYear * 12 + jalaliMonth - 1).ToString() &&
            r.GroupLabel == $"{JalaliMonthNames[jalaliMonth - 1]} {jalaliYear}");
    }

    [Fact]
    public async Task Cash_basis_recognizes_a_full_payment_on_a_non_installment_policy()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var salisLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var today = IranClock.Today();

        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-PNLF-{Guid.NewGuid():N}"[..16], salisLineId, null, "مشتری پرداخت کامل", null, null,
            Vehicle: new VehicleInput("۹۹ب۹۹۷", null, null, null, null, null),
            Property: null,
            today, today, today.AddYears(1),
            NetPremium: 10_000_000m, ServiceFee: 0m, MarketerId: null, PreviousInsurer: null, IsRenewal: false,
            AgencyCommissionPercent: 10m, PaymentType: "cash"));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        AgencyContext.Current = fixture.AgencyAId;
        var policyRow = await seedContext.Policies.FirstAsync(p => p.Id == policy!.PolicyId);
        policyRow.RequiresVerification = false;
        policyRow.Status = Aqsat.Domain.Enums.PolicyStatus.Active;
        await seedContext.SaveChangesAsync();

        var boxes = await client.GetFromJsonAsync<List<CashBoxDto>>("/api/settings/cash-and-bank/cash-boxes");
        var cashBoxId = Assert.Single(boxes!.Where(c => c.IsActive)).Id;

        var fullPay = await client.PostAsJsonAsync(
            $"/api/policies/{policy!.PolicyId}/record-full-payment",
            new RecordFullPaymentRequest(10_000_000m, today, "نقدی", null,
                MethodType: Aqsat.Domain.Enums.PaymentMethod.Cash, CashBoxId: cashBoxId));
        fullPay.EnsureSuccessStatusCode();

        var cash = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Cash");
        Assert.NotNull(cash);
        Assert.Equal(1_000_000m, cash!.AgencyCommissionIncome);
        Assert.Equal(1_000_000m, cash.TotalIncome);
        Assert.Equal(0m, cash.TotalExpense);
        Assert.Equal(1_000_000m, cash.NetProfit);
    }

    [Fact]
    public async Task Cash_basis_recognizes_a_down_payment_only_on_an_installment_policy()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var salisLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var today = IranClock.Today();

        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-PNLD-{Guid.NewGuid():N}"[..16], salisLineId, null, "مشتری پیش‌پرداخت", null, null,
            Vehicle: new VehicleInput("۹۹ب۹۹۶", null, null, null, null, null),
            Property: null,
            today, today, today.AddYears(1),
            NetPremium: 10_000_000m, ServiceFee: 0m, MarketerId: null, PreviousInsurer: null, IsRenewal: false,
            AgencyCommissionPercent: 10m));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        var scheduleResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy!.PolicyId}/schedule", new ScheduleRequest(2_000_000m, 2));
        scheduleResponse.EnsureSuccessStatusCode();

        AgencyContext.Current = fixture.AgencyAId;
        var policyRow = await seedContext.Policies.FirstAsync(p => p.Id == policy.PolicyId);
        policyRow.RequiresVerification = false;
        policyRow.Status = Aqsat.Domain.Enums.PolicyStatus.Active;
        await seedContext.SaveChangesAsync();

        var receiveDownPaymentResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/receive-down-payment", new ReceiveDownPaymentRequest(today, null));
        receiveDownPaymentResponse.EnsureSuccessStatusCode();

        var cash = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Cash");
        Assert.NotNull(cash);
        Assert.Equal(200_000m, cash!.AgencyCommissionIncome);
        Assert.Equal(200_000m, cash.TotalIncome);
        Assert.Equal(0m, cash.TotalExpense);
        Assert.Equal(200_000m, cash.NetProfit);
    }

    [Fact]
    public async Task Cash_basis_income_returns_to_zero_after_the_payment_is_reversed()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var salisLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var today = IranClock.Today();

        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-PNLR-{Guid.NewGuid():N}"[..16], salisLineId, null, "مشتری برگشت پرداخت", null, null,
            Vehicle: new VehicleInput("۹۹ب۹۹۵", null, null, null, null, null),
            Property: null,
            today, today, today.AddYears(1),
            NetPremium: 10_000_000m, ServiceFee: 0m, MarketerId: null, PreviousInsurer: null, IsRenewal: false,
            AgencyCommissionPercent: 10m, PaymentType: "cash"));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        AgencyContext.Current = fixture.AgencyAId;
        var policyRow = await seedContext.Policies.FirstAsync(p => p.Id == policy!.PolicyId);
        policyRow.RequiresVerification = false;
        policyRow.Status = Aqsat.Domain.Enums.PolicyStatus.Active;
        await seedContext.SaveChangesAsync();

        var boxes = await client.GetFromJsonAsync<List<CashBoxDto>>("/api/settings/cash-and-bank/cash-boxes");
        var cashBoxId = Assert.Single(boxes!.Where(c => c.IsActive)).Id;

        var fullPay = await client.PostAsJsonAsync(
            $"/api/policies/{policy!.PolicyId}/record-full-payment",
            new RecordFullPaymentRequest(10_000_000m, today, "نقدی", null,
                MethodType: Aqsat.Domain.Enums.PaymentMethod.Cash, CashBoxId: cashBoxId));
        fullPay.EnsureSuccessStatusCode();

        var before = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Cash");
        Assert.Equal(1_000_000m, before!.TotalIncome);

        var paymentId = await seedContext.Payments.AsNoTracking()
            .Where(p => p.InstallmentIdHint == policy.PolicyId && !p.IsDeleted)
            .Select(p => p.Id)
            .SingleAsync();

        var reverseResponse = await client.PostAsync($"/api/payments/{paymentId}/reverse", null);
        reverseResponse.EnsureSuccessStatusCode();

        // The reversed payment is soft-deleted, so the cash basis must not keep counting it.
        var after = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Cash");
        Assert.NotNull(after);
        Assert.Equal(0m, after!.AgencyCommissionIncome);
        Assert.Equal(0m, after.ServiceFeeIncome);
        Assert.Equal(0m, after.TotalIncome);
        Assert.Equal(0m, after.NetProfit);
    }

    [Fact]
    public async Task Cash_basis_ignores_an_allocation_that_is_soft_deleted_while_its_payment_stays_live()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var salisLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var today = IranClock.Today();

        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-PNLA-{Guid.NewGuid():N}"[..16], salisLineId, null, "مشتری حذف تخصیص", null, null,
            Vehicle: new VehicleInput("۹۹ب۹۹۴", null, null, null, null, null),
            Property: null,
            today, today, today.AddYears(1),
            NetPremium: 10_000_000m, ServiceFee: 0m, MarketerId: null, PreviousInsurer: null, IsRenewal: false,
            AgencyCommissionPercent: 10m));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        var scheduleResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy!.PolicyId}/schedule", new ScheduleRequest(2_000_000m, 2));
        scheduleResponse.EnsureSuccessStatusCode();

        AgencyContext.Current = fixture.AgencyAId;
        var policyRow = await seedContext.Policies.FirstAsync(p => p.Id == policy.PolicyId);
        policyRow.RequiresVerification = false;
        policyRow.Status = Aqsat.Domain.Enums.PolicyStatus.Active;
        await seedContext.SaveChangesAsync();

        var receiveDownPaymentResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/receive-down-payment", new ReceiveDownPaymentRequest(today, null));
        receiveDownPaymentResponse.EnsureSuccessStatusCode();

        var firstInstallmentId = await seedContext.Installments
            .Where(i => i.PolicyId == policy.PolicyId && i.SeqNo == 1)
            .Select(i => i.Id)
            .FirstAsync();
        var paymentResponse = await client.PostAsJsonAsync("/api/payments", new RecordPaymentRequest(
            firstInstallmentId, 4_000_000m, today, "نقدی", null));
        paymentResponse.EnsureSuccessStatusCode();

        // 2,000,000 down + 4,000,000 installment = 60% of 10,000,000, i.e. 600,000 commission.
        var before = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Cash");
        Assert.Equal(600_000m, before!.TotalIncome);

        // Delete only the allocation row and leave the Payment live. The global soft-delete query
        // filter must hide the allocation, so its 4,000,000 stops counting as collected income.
        AgencyContext.Current = fixture.AgencyAId;
        var allocation = await seedContext.PaymentAllocations.FirstAsync(a => a.InstallmentId == firstInstallmentId);
        allocation.IsDeleted = true;
        allocation.DeletedAt = DateTimeOffset.UtcNow;
        await seedContext.SaveChangesAsync();

        var after = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Cash");
        Assert.NotNull(after);
        Assert.Equal(200_000m, after!.AgencyCommissionIncome);
        Assert.Equal(200_000m, after.TotalIncome);
    }

    /// <summary>
    /// Cash-basis income is a ratio (collected / TotalReceivable) times the stored commission, and a
    /// ratio like 1/3 never terminates: the raw value came back as 1196999.9999999999999999999999 in
    /// production. ReportsController rounds each line item to two decimals before totalling, so the
    /// API must never ship a money value with more than two decimals. Without that rounding this test
    /// fails twice: the total is 199,999.99999… instead of 200,000, and the scale check trips.
    /// </summary>
    [Fact]
    public async Task Cash_basis_money_values_are_rounded_to_two_decimals_on_a_repeating_ratio()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var salisLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var today = IranClock.Today();

        // TotalReceivable 3,000,000 and 1,000,000 collected = exactly 1/3 — a repeating decimal.
        // Commission 10% of 3,000,000 = 300,000, so 300,000 * (1/3) is 99,999.99999… unrounded.
        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-PNLRND-{Guid.NewGuid():N}"[..16], salisLineId, null, "مشتری گرد کردن", null, null,
            Vehicle: new VehicleInput("۹۹ب۹۹۳", null, null, null, null, null),
            Property: null,
            today, today, today.AddYears(1),
            NetPremium: 3_000_000m, ServiceFee: 0m, MarketerId: null, PreviousInsurer: null, IsRenewal: false,
            AgencyCommissionPercent: 10m));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        var scheduleResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy!.PolicyId}/schedule", new ScheduleRequest(1_000_000m, 2));
        scheduleResponse.EnsureSuccessStatusCode();

        AgencyContext.Current = fixture.AgencyAId;
        var policyRow = await seedContext.Policies.FirstAsync(p => p.Id == policy.PolicyId);
        policyRow.RequiresVerification = false;
        policyRow.Status = Aqsat.Domain.Enums.PolicyStatus.Active;
        await seedContext.SaveChangesAsync();

        var receiveDownPaymentResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/receive-down-payment", new ReceiveDownPaymentRequest(today, null));
        receiveDownPaymentResponse.EnsureSuccessStatusCode();

        var firstInstallmentId = await seedContext.Installments
            .Where(i => i.PolicyId == policy.PolicyId && i.SeqNo == 1)
            .Select(i => i.Id)
            .FirstAsync();
        var paymentResponse = await client.PostAsJsonAsync("/api/payments", new RecordPaymentRequest(
            firstInstallmentId, 1_000_000m, today, "نقدی", null));
        paymentResponse.EnsureSuccessStatusCode();

        // Down payment 1/3 (=100,000) plus installment 1/3 (=100,000): 200,000 exactly, and every
        // value in the payload must already sit on two decimals.
        var cash = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Cash");
        Assert.NotNull(cash);
        Assert.Equal(200_000m, cash!.AgencyCommissionIncome);
        Assert.Equal(200_000m, cash.TotalIncome);
        Assert.Equal(200_000m, cash.NetProfit);

        AssertTwoDecimals(cash.AgencyCommissionIncome, cash.ServiceFeeIncome,
            cash.MarketerCommissionExpense, cash.DefaultWriteOffExpense, cash.TotalIncome,
            cash.TotalExpense, cash.NetProfit, cash.OperatingExpense, cash.MarketerCommissionPaid);
        Assert.NotEmpty(cash.ByLine);
        Assert.NotEmpty(cash.ByMonth);
        Assert.NotEmpty(cash.ByMarketer);
        foreach (var row in cash.ByLine.Concat(cash.ByMarketer).Concat(cash.ByMonth))
        {
            AssertTwoDecimals(row.AgencyCommissionIncome, row.ServiceFeeIncome,
                row.MarketerCommissionExpense, row.DefaultWriteOffExpense, row.TotalIncome,
                row.TotalExpense, row.NetProfit, row.OperatingExpense);
        }

        // Rounding per line keeps the report internally consistent: the parts still add up.
        Assert.Equal(cash.NetProfit, cash.ByMonth.Sum(r => r.NetProfit));
        Assert.Equal(cash.NetProfit, cash.ByLine.Sum(r => r.NetProfit));
    }

    /// <summary>
    /// ServiceFee coverage the first test lacks (it uses ServiceFee 0). NetPremium 10,000,000,
    /// ServiceFee 2,000,000 → TotalReceivable 12,000,000. Agency commission 10% = 1,000,000;
    /// marketer rate 10% of NetPremium ONLY (CLAUDE.md money rules — never TotalReceivable) =
    /// 1,000,000. Down payment 2,400,000 (20%), 2 installments of 4,800,000 (40% each). Commission
    /// slices: down 200,000, each installment 400,000.
    /// Every breakdown (ByLine, ByMarketer, ByMonth) must add back to the totals field by field under
    /// both bases — in particular the service fee must land in the marketer's row, not vanish.
    /// </summary>
    [Fact]
    public async Task Service_fee_is_income_only_and_every_breakdown_adds_back_to_the_totals_under_both_bases()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var salisLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var today = IranClock.Today();
        const string marketerName = "بازاریاب کارمزد خدمات";

        var marketerResponse = await client.PostAsJsonAsync(
            "/api/marketers", new CreateMarketerRequest(marketerName, "09129990001", null, "Independent", null));
        marketerResponse.EnsureSuccessStatusCode();
        var marketer = await marketerResponse.Content.ReadFromJsonAsync<MarketerDto>();

        var rateResponse = await client.PostAsJsonAsync(
            $"/api/marketers/{marketer!.Id}/rates", new SetMarketerRateRequest(salisLineId, 10m, today.AddDays(-30)));
        rateResponse.EnsureSuccessStatusCode();

        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-PNLFEE-{Guid.NewGuid():N}"[..16], salisLineId, null, "مشتری کارمزد خدمات", null, null,
            Vehicle: new VehicleInput("۹۹ب۹۹۴", null, null, null, null, null),
            Property: null,
            today, today, today.AddYears(1),
            NetPremium: 10_000_000m, ServiceFee: 2_000_000m, MarketerId: marketer.Id, PreviousInsurer: null, IsRenewal: false,
            AgencyCommissionPercent: 10m));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        var scheduleResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy!.PolicyId}/schedule", new ScheduleRequest(2_400_000m, 2));
        scheduleResponse.EnsureSuccessStatusCode();

        AgencyContext.Current = fixture.AgencyAId;
        var policyRow = await seedContext.Policies.FirstAsync(p => p.Id == policy.PolicyId);
        policyRow.RequiresVerification = false;
        policyRow.Status = Aqsat.Domain.Enums.PolicyStatus.Active;
        await seedContext.SaveChangesAsync();

        var receiveDownPaymentResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/receive-down-payment", new ReceiveDownPaymentRequest(today, null));
        receiveDownPaymentResponse.EnsureSuccessStatusCode();

        var firstInstallmentId = await seedContext.Installments
            .Where(i => i.PolicyId == policy.PolicyId && i.SeqNo == 1)
            .Select(i => i.Id)
            .FirstAsync();
        var paymentResponse = await client.PostAsJsonAsync("/api/payments", new RecordPaymentRequest(
            firstInstallmentId, 4_800_000m, today, "نقدی", null));
        paymentResponse.EnsureSuccessStatusCode();

        var accrual = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Accrual");
        Assert.NotNull(accrual);
        Assert.Equal(1_000_000m, accrual!.AgencyCommissionIncome);
        Assert.Equal(2_000_000m, accrual.ServiceFeeIncome);
        Assert.Equal(3_000_000m, accrual.TotalIncome);
        // Base is NetPremium: 200,000 down + 400,000 first installment. Had the service fee leaked
        // into the base (TotalReceivable), this would read 720,000.
        Assert.Equal(600_000m, accrual.MarketerCommissionExpense);
        Assert.Equal(600_000m, accrual.TotalExpense);
        Assert.Equal(2_400_000m, accrual.NetProfit);

        // Cash: 2,400,000 + 4,800,000 = 7,200,000 of 12,000,000 collected = 60% of each income
        // component — commission 600,000, service fee 1,200,000.
        var cash = await client.GetFromJsonAsync<PnlResultDto>(
            $"/api/reports/pnl?from={Iso(today)}&to={Iso(today)}&basis=Cash");
        Assert.NotNull(cash);
        Assert.Equal(600_000m, cash!.AgencyCommissionIncome);
        Assert.Equal(1_200_000m, cash.ServiceFeeIncome);
        Assert.Equal(1_800_000m, cash.TotalIncome);
        Assert.Equal(600_000m, cash.MarketerCommissionExpense);
        Assert.Equal(1_200_000m, cash.NetProfit);

        foreach (var report in new[] { accrual, cash })
        {
            AssertBreakdownAddsUp(report, report.ByLine.Select(r => (r.AgencyCommissionIncome, r.ServiceFeeIncome,
                r.MarketerCommissionExpense, r.DefaultWriteOffExpense, r.TotalIncome, r.TotalExpense, r.NetProfit)));
            AssertBreakdownAddsUp(report, report.ByMarketer.Select(r => (r.AgencyCommissionIncome, r.ServiceFeeIncome,
                r.MarketerCommissionExpense, r.DefaultWriteOffExpense, r.TotalIncome, r.TotalExpense, r.NetProfit)));
            AssertBreakdownAddsUp(report, report.ByMonth.Select(r => (r.AgencyCommissionIncome, r.ServiceFeeIncome,
                r.MarketerCommissionExpense, r.DefaultWriteOffExpense, r.TotalIncome, r.TotalExpense, r.NetProfit)));

            var marketerRow = Assert.Single(report.ByMarketer, r => r.GroupLabel == marketerName);
            Assert.Equal(report.ServiceFeeIncome, marketerRow.ServiceFeeIncome);
            Assert.Equal(report.MarketerCommissionExpense, marketerRow.MarketerCommissionExpense);
        }
    }

    private static void AssertBreakdownAddsUp(
        PnlResultDto report,
        IEnumerable<(decimal Commission, decimal ServiceFee, decimal Marketer, decimal WriteOff, decimal Income, decimal Expense, decimal Net)> rows)
    {
        var list = rows.ToList();
        Assert.Equal(report.AgencyCommissionIncome, list.Sum(r => r.Commission));
        Assert.Equal(report.ServiceFeeIncome, list.Sum(r => r.ServiceFee));
        Assert.Equal(report.MarketerCommissionExpense, list.Sum(r => r.Marketer));
        Assert.Equal(report.DefaultWriteOffExpense, list.Sum(r => r.WriteOff));
        Assert.Equal(report.TotalIncome, list.Sum(r => r.Income));
        Assert.Equal(report.TotalExpense, list.Sum(r => r.Expense));
        Assert.Equal(report.NetProfit, list.Sum(r => r.Net));
    }

    private static void AssertTwoDecimals(params decimal[] values)
    {
        foreach (var value in values)
        {
            Assert.True(decimal.Round(value, 2) == value, $"{value} has more than two decimals.");
        }
    }

    private static readonly string[] JalaliMonthNames =
        ["فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"];

    private sealed record CashBoxDto(Guid Id, string Name, bool IsActive);
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Policies;

/// <summary>
/// «تسویهٔ مطالبه از مشتری» — receipts against the debt a cancellation leaves behind. Soulful
/// endpoints tests: partial receipts keep the claim open and owed (rule 21/22 style), the full
/// receipt settles it, overpayment is rejected, the same ClientRequestId returns the same receipt
/// (rule 24), and once money has arrived the cancellation can no longer be reopened.
/// </summary>
[Collection(TestCollections.Api2)]
public class CustomerReceivableSettlementEndpointTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public CustomerReceivableSettlementEndpointTests(Api2Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Full_receipt_settles_the_receivable_and_drops_it_from_aging()
    {
        var (client, agencyId, receivableId, amount, _) = await SeedReceivableAsync();

        var settle = await client.PostAsJsonAsync($"/api/receivables/{receivableId}/settle",
            new SettleReceivableRequest(amount, IranClock.Today(), "نقدی",
                MethodType: PaymentMethod.Cash));
        settle.EnsureSuccessStatusCode();
        var result = await settle.Content.ReadFromJsonAsync<ReceivableSettlementResultDto>();
        Assert.NotNull(result);
        Assert.Equal(receivableId, result!.ReceivableId);
        Assert.Equal(amount, result.Amount);
        Assert.Equal(amount, result.PaidAmount);
        Assert.Equal(0m, result.Remaining);
        Assert.Equal(CustomerReceivableStatus.Settled.ToString(), result.Status);

        Guid customerId;
        Guid policyId;
        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            var receivable = await verify.CustomerReceivables.AsNoTracking()
                .SingleAsync(r => r.Id == receivableId);
            customerId = receivable.CustomerId;
            policyId = receivable.PolicyId;
            Assert.Equal(amount, receivable.PaidAmount);
            Assert.Equal(CustomerReceivableStatus.Settled, receivable.Status);
            Assert.Equal(IranClock.Today(), receivable.SettledOn);

            // A settlement receipt is a real Payment carrying the receivable as both the hint and
            // the relationship — it never lands in the agency's remittance liability.
            var payment = await verify.Payments.AsNoTracking()
                .SingleOrDefaultAsync(p => p.CustomerReceivableId == receivableId);
            Assert.NotNull(payment);
            Assert.Equal(receivableId, payment!.InstallmentIdHint);
            Assert.Equal(amount, payment.Amount);
            Assert.Equal(customerId, payment.CustomerId);

            Assert.True(await verify.AuditEntries.AsNoTracking().AnyAsync(a =>
                a.PolicyId == policyId && a.EntityType == nameof(Payment)
                && a.Description.Contains("تسویهٔ مطالبه") && a.Description.Contains($"{amount:#,0}")));
            Assert.True(await verify.AuditEntries.AsNoTracking().AnyAsync(a =>
                a.EntityId == receivableId && a.Description.Contains("تسویهٔ کامل مطالبه")));
        }

        // The settled claim leaves the aging report: no row may owe anything anymore.
        var aging = await client.GetFromJsonAsync<AgingReportDto>("/api/reports/aging");
        Assert.DoesNotContain(aging!.Rows, r => r.CustomerId == customerId);
    }

    [Fact]
    public async Task Partial_receipt_keeps_the_claim_open_and_shoreline_drops_on_full_payment()
    {
        var (client, agencyId, receivableId, amount, _) = await SeedReceivableAsync();
        // Toman is an integer unit (the table stores scale 0), so the half must be floored.
        var partial = Math.Floor(amount / 2m);

        var first = await client.PostAsJsonAsync($"/api/receivables/{receivableId}/settle",
            new SettleReceivableRequest(partial, IranClock.Today(), "نقدی", MethodType: PaymentMethod.Cash));
        first.EnsureSuccessStatusCode();
        var firstResult = await first.Content.ReadFromJsonAsync<ReceivableSettlementResultDto>();
        Assert.Equal(CustomerReceivableStatus.PartiallyPaid.ToString(), firstResult!.Status);
        Assert.Equal(partial, firstResult.PaidAmount);
        Assert.Equal(amount - partial, firstResult.Remaining);

        Guid customerId;
        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            var receivable = await verify.CustomerReceivables.AsNoTracking().SingleAsync(r => r.Id == receivableId);
            customerId = receivable.CustomerId;
            Assert.Equal(CustomerReceivableStatus.PartiallyPaid, receivable.Status);
            Assert.Null(receivable.SettledOn);
        }

        var aging = await client.GetFromJsonAsync<AgingReportDto>("/api/reports/aging");
        var row = Assert.Single(aging!.Rows, r => r.CustomerId == customerId);
        Assert.Equal(amount - partial, row.ReceivableOpen);
        Assert.Equal(amount - partial, row.TotalOpen);

        // The rest pays the claim off; the aging row disappears and the file shows a settled claim.
        var second = await client.PostAsJsonAsync($"/api/receivables/{receivableId}/settle",
            new SettleReceivableRequest(amount - partial, IranClock.Today(), "نقدی", MethodType: PaymentMethod.Cash));
        second.EnsureSuccessStatusCode();
        var secondResult = await second.Content.ReadFromJsonAsync<ReceivableSettlementResultDto>();
        Assert.Equal(CustomerReceivableStatus.Settled.ToString(), secondResult!.Status);
        Assert.Equal(0m, secondResult.Remaining);

        var agingAfter = await client.GetFromJsonAsync<AgingReportDto>("/api/reports/aging");
        Assert.DoesNotContain(agingAfter!.Rows, r => r.CustomerId == customerId);
    }

    [Fact]
    public async Task Overpayment_above_the_remaining_balance_is_refused()
    {
        var (client, agencyId, receivableId, amount, _) = await SeedReceivableAsync();

        var overpay = await client.PostAsJsonAsync($"/api/receivables/{receivableId}/settle",
            new SettleReceivableRequest(amount + 1, IranClock.Today(), "نقدی", MethodType: PaymentMethod.Cash));
        Assert.Equal(HttpStatusCode.BadRequest, overpay.StatusCode);
        Assert.Contains("ماندهٔ مطالبه", await overpay.Content.ReadAsStringAsync());

        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            Assert.Equal(0, await verify.Payments.AsNoTracking().CountAsync(p => p.CustomerReceivableId == receivableId));
        }
    }

    [Fact]
    public async Task The_same_ClientRequestId_returns_the_same_receipt_and_creates_one_payment()
    {
        var (client, agencyId, receivableId, amount, _) = await SeedReceivableAsync();
        var requestId = Guid.NewGuid();

        var firstRequest = new SettleReceivableRequest(amount, IranClock.Today(), "نقدی",
            ClientRequestId: requestId, MethodType: PaymentMethod.Cash);
        var first = await client.PostAsJsonAsync($"/api/receivables/{receivableId}/settle", firstRequest);
        first.EnsureSuccessStatusCode();
        var firstResult = await first.Content.ReadFromJsonAsync<ReceivableSettlementResultDto>();

        var retry = await client.PostAsJsonAsync($"/api/receivables/{receivableId}/settle", firstRequest);
        retry.EnsureSuccessStatusCode();
        var retryResult = await retry.Content.ReadFromJsonAsync<ReceivableSettlementResultDto>();
        Assert.Equal(firstResult!.PaymentId, retryResult!.PaymentId);
        Assert.Equal(CustomerReceivableStatus.Settled.ToString(), retryResult.Status);

        await using (var verify = TestDbContextFactory.Create(TestCollections.Api2))
        {
            AgencyContext.Current = agencyId;
            Assert.Equal(1, await verify.Payments.AsNoTracking().CountAsync(p => p.CustomerReceivableId == receivableId));
        }
    }

    [Fact]
    public async Task Once_received_the_cancellation_cannot_be_reopened()
    {
        var (client, _, receivableId, amount, policyId) = await SeedReceivableAsync();

        (await client.PostAsJsonAsync($"/api/receivables/{receivableId}/settle",
            new SettleReceivableRequest(amount, IranClock.Today(), "نقدی", MethodType: PaymentMethod.Cash)))
            .EnsureSuccessStatusCode();

        var reopen = await client.PutAsJsonAsync(
            $"/api/policies/{policyId}/reopen", new { reason = "درخواست برگشت پس از وصول" });
        Assert.Equal(HttpStatusCode.BadRequest, reopen.StatusCode);
        Assert.Contains("وصول‌شده", await reopen.Content.ReadAsStringAsync());
    }

    private async Task<(HttpClient Client, Guid AgencyId, Guid ReceivableId, decimal Amount, Guid PolicyId)> SeedReceivableAsync()
    {
        var (client, lineId, agencyId) = await SeedAsync();
        var today = IranClock.Today();
        var policy = await CreateInstallmentPolicyAsync(client, lineId, today.AddDays(-70));
        (await client.PostAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/schedule", new ScheduleRequest(0m, 3)))
            .EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/cancel", new { reason = "عدم پرداخت اقساط" }))
            .EnsureSuccessStatusCode();

        await using var context = TestDbContextFactory.Create(TestCollections.Api2);
        AgencyContext.Current = agencyId;
        var receivable = await context.CustomerReceivables.AsNoTracking()
            .SingleAsync(r => r.PolicyId == policy.PolicyId);
        return (client, agencyId, receivable.Id, receivable.Amount, policy.PolicyId);
    }

    private async Task<(HttpClient Client, Guid LineId, Guid AgencyId)> SeedAsync()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api2);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);

        var lineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        return (client, lineId, fixture.AgencyAId);
    }

    private static async Task<CreatePolicyResultDto> CreateInstallmentPolicyAsync(
        HttpClient client, Guid lineId, DateOnly start)
    {
        var response = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-SET-{Guid.NewGuid():N}"[..16], lineId, null, "مشتری تسویه", null, null,
            Vehicle: new VehicleInput("۴۴د۴۴۴", null, null, null, null, null),
            Property: null,
            start, start, start.AddYears(1),
            10_000_000m, 0m, null, null, false));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;
    }
}

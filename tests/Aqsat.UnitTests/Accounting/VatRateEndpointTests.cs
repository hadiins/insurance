using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Accounting;

/// <summary>
/// The statutory VAT («مالیات بر ارزش افزوده») on the agency's own service fee is dated, not a
/// constant: the rate is looked up for the policy's issue date and locked onto Policy.VatAmount, so
/// changing the rate later can never rewrite a policy already issued, and the customer's bill
/// (TotalReceivable) carries the tax the law charged on that date.
/// </summary>
[Collection(TestCollections.Api2)]
public class VatRateEndpointTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public VatRateEndpointTests(Api2Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Issuance_locks_the_dated_vat_rate_onto_the_service_fee_and_a_later_rate_change_never_rewrites_it()
    {
        var (fixture, seedContext, client) = await SeedAsync();
        var salisLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var issueDate = new DateOnly(2026, 1, 1);

        // 10% applies from 30 days before the issue date — the row effective ON 1 Jan 2026.
        var rateResponse = await client.PostAsJsonAsync("/api/settings/vat-rates", new SetVatRateRequest(10m, issueDate.AddDays(-30)));
        rateResponse.EnsureSuccessStatusCode();

        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-VAT-{Guid.NewGuid():N}"[..16], salisLineId, null, "مشتری مالیات ارزش افزوده", null, null,
            Vehicle: new VehicleInput("۱۳ب۱۳۰", null, null, null, null, null),
            Property: null,
            issueDate, issueDate, issueDate.AddYears(1),
            10_000_000m, 500_000m, null, null, false));
        policyResponse.EnsureSuccessStatusCode();
        var created = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        AgencyContext.Current = fixture.AgencyAId;
        var policy = await seedContext.Policies.AsNoTracking().SingleAsync(p => p.Id == created!.PolicyId);

        // 10% of the 500,000 service fee — never of the premium, and never commissionable.
        Assert.Equal(50_000m, policy.VatAmount);
        // The customer owes premium + fee + VAT; the tax reaches the bill, not the P&L.
        Assert.Equal(10_550_000m, policy.TotalReceivable);

        // Once 9% supersedes 10%, the already-issued policy keeps the 10% it was charged.
        var changeResponse = await client.PostAsJsonAsync(
            "/api/settings/vat-rates", new SetVatRateRequest(9m, issueDate.AddDays(1)));
        changeResponse.EnsureSuccessStatusCode();

        var unchanged = await seedContext.Policies.AsNoTracking().SingleAsync(p => p.Id == policy.Id);
        Assert.Equal(50_000m, unchanged.VatAmount);
        Assert.Equal(10_550_000m, unchanged.TotalReceivable);

        // The dated history shows both rows: the 10% row closes the day BEFORE the 9% row starts
        // (which is one day after the issue date), never a silent in-place edit of the old row.
        var history = await client.GetFromJsonAsync<List<VatRateDto>>("/api/settings/vat-rates");
        Assert.Equal(2, history!.Count);
        var closed = history.Single(r => r.RatePercent == 10m);
        Assert.Equal(issueDate, closed.EffectiveTo);
    }

    [Fact]
    public async Task Without_a_configured_rate_no_vat_is_charged_so_existing_numbering_is_untouched()
    {
        var (fixture, seedContext, client) = await SeedAsync();
        var salisLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var issueDate = new DateOnly(2026, 1, 1);

        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-VAT-{Guid.NewGuid():N}"[..16], salisLineId, null, "مشتری بدون مالیات", null, null,
            Vehicle: new VehicleInput("۱۳ب۱۳۱", null, null, null, null, null),
            Property: null,
            issueDate, issueDate, issueDate.AddYears(1),
            10_000_000m, 500_000m, null, null, false));
        policyResponse.EnsureSuccessStatusCode();
        var created = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        AgencyContext.Current = fixture.AgencyAId;
        var policy = await seedContext.Policies.AsNoTracking().SingleAsync(p => p.Id == created!.PolicyId);

        Assert.Equal(0m, policy.VatAmount);
        Assert.Equal(10_500_000m, policy.TotalReceivable);
    }

    private async Task<(DevSeeder.SeededAuthFixture Fixture, AppDbContext SeedContext, HttpClient Client)> SeedAsync()
    {
        var seedContext = TestDbContextFactory.Create(TestCollections.Api2);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        return (fixture, seedContext, client);
    }
}

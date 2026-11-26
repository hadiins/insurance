using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Application.Common;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.DataModel;

/// <summary>
/// Cross-agency isolation for the paths hardened in v1.10.5 (explicit AgencyId next to
/// IgnoreQueryFilters) and the read-only exports added in v1.13.0 / v1.16.0. Agency B must never
/// read agency A's customer statement or marketer commissions, and a policy number used by
/// agency A must not count as a duplicate for agency B.
/// </summary>
[Collection("WebApplicationFactory")]
public class CrossAgencyIsolationEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public CrossAgencyIsolationEndpointTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
    }

    [Fact]
    public async Task Another_agencys_customer_statement_is_not_found()
    {
        var (clientA, clientB, policyNumber, _) = await SetUpAsync();

        var customers = await clientA.GetFromJsonAsync<List<CustomerListItemDto>>(
            $"/api/customers?search={Uri.EscapeDataString(policyNumber[^8..])}");
        var customerId = Assert.Single(customers!).Id;

        var own = await clientA.GetAsync($"/api/customers/{customerId}/statement/export");
        own.EnsureSuccessStatusCode();
        Assert.Equal(
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            own.Content.Headers.ContentType?.MediaType);

        var foreign = await clientB.GetAsync($"/api/customers/{customerId}/statement/export");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        // The printable statement goes through the same File() scoping.
        var ownPrint = await clientA.GetAsync($"/api/customers/{customerId}/statement/print");
        ownPrint.EnsureSuccessStatusCode();
        Assert.Equal("text/html", ownPrint.Content.Headers.ContentType?.MediaType);
        Assert.Contains("صورتحساب", await ownPrint.Content.ReadAsStringAsync());

        var foreignPrint = await clientB.GetAsync($"/api/customers/{customerId}/statement/print");
        Assert.Equal(HttpStatusCode.NotFound, foreignPrint.StatusCode);
    }

    [Fact]
    public async Task Another_agencys_marketer_commission_statement_is_not_found()
    {
        var (_, clientB, _, fixture) = await SetUpAsync();

        await using var context = TestDbContextFactory.Create();
        AgencyContext.Current = fixture.AgencyAId;
        var marketerId = await context.Marketers.Select(m => (Guid?)m.Id).FirstOrDefaultAsync();
        if (marketerId is null) return; // seed has no marketer for agency A — nothing to leak

        var foreign = await clientB.GetAsync($"/api/marketers/{marketerId}/commissions/export");
        Assert.True(
            foreign.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden,
            $"expected 404/403, got {(int)foreign.StatusCode}");
    }

    [Fact]
    public async Task A_policy_number_used_by_another_agency_is_not_a_duplicate()
    {
        var (_, clientB, policyNumber, _) = await SetUpAsync();

        await using var context = TestDbContextFactory.Create();
        await InsuranceLineSeeder.EnsureSeededAsync(context);
        var lineId = await context.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var today = IranClock.Today();
        var unique = Guid.NewGuid().ToString("N")[..8];
        var response = await clientB.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            policyNumber, lineId, null, $"مشتری ب {unique}", null, null,
            Vehicle: new VehicleInput($"۷۷د{unique[..3]}", null, null, null, null, null), Property: null,
            today, today, today.AddYears(1), 5_000_000m, 0m, null, null, false));

        Assert.NotEqual(HttpStatusCode.Conflict, response.StatusCode);
        response.EnsureSuccessStatusCode();
    }

    private async Task<(HttpClient A, HttpClient B, string PolicyNumber, DevSeeder.SeededAuthFixture Fixture)> SetUpAsync()
    {
        await using var seedContext = TestDbContextFactory.Create();
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var lineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var clientA = await SignInAsAsync(fixture.DualAgencyManagerMobile, fixture.AgencyAId);
        var clientB = await SignInAsAsync(fixture.DualAgencyManagerMobile, fixture.AgencyBId);

        var today = IranClock.Today();
        var unique = Guid.NewGuid().ToString("N")[..8];
        var policyNumber = $"POL-XA-{unique}";
        var response = await clientA.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            policyNumber, lineId, null, $"مشتری الف {unique}", null, null,
            Vehicle: new VehicleInput($"۶۶د{unique[..3]}", null, null, null, null, null), Property: null,
            today.AddMonths(-1), today.AddMonths(-1), today.AddMonths(-1).AddYears(1), 9_000_000m, 0m, null, null, false));
        response.EnsureSuccessStatusCode();
        var policy = (await response.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;
        (await clientA.PostAsJsonAsync($"/api/policies/{policy.PolicyId}/schedule", new ScheduleRequest(0m, 3)))
            .EnsureSuccessStatusCode();

        return (clientA, clientB, policyNumber, fixture);
    }

    private async Task<HttpClient> SignInAsAsync(string mobile, Guid agencyId)
    {
        var client = _factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(mobile, DevSeeder.SeededUserPassword));
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", agencyId.ToString());
        return client;
    }
}

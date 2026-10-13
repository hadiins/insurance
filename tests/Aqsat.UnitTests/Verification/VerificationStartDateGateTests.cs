using Aqsat.Api.Contracts;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Aqsat.UnitTests.Verification;

/// <summary>
/// Owner-set per-agency verification boundary (owner decision 2026-10-13, change 2). An installment
/// policy is HISTORICAL — RequiresVerification=false, no credit consumed — only when BOTH its
/// IssueDate and StartDate predate the agency's OrgSettings.VerificationStartDate. This lets an
/// agency backfill policies it issued before onboarding without paying for verification already
/// done, while every policy dated on/after the boundary runs the full chain.
///
/// The policy is created through the REAL POST /api/policies endpoint (like
/// PolicyVerificationEndpointTests) because the gate stamping lives in PoliciesController and never
/// runs on a directly-seeded row. api.ir is never reached — these tests only assert the creation
/// stamp, so no IApiIrClient stub is needed.
/// </summary>
[Collection("WebApplicationFactory")]
public class VerificationStartDateGateTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public VerificationStartDateGateTests(WebApplicationFactory<Program> factory) => _factory = factory;

    /// <summary>Seeds the auth fixture + customer, sets the agency's VerificationStartDate, enables
    /// the customer portal (wizard setup data), logs in as agency A's operator, and returns
    /// everything a test needs to POST a policy and read it back.</summary>
    private async Task<(HttpClient Client, DevSeeder.SeededAuthFixture Fixture, Guid CustomerId, Guid LineId)>
        SeedAsync(DateOnly? verificationStartDate)
    {
        await using var seed = TestDbContextFactory.Create();
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seed);
        await InsuranceLineSeeder.EnsureSeededAsync(seed);
        var lineId = await seed.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        AgencyContext.Current = fixture.AgencyAId;
        var customer = new Customer
        {
            AgencyId = fixture.AgencyAId,
            ExternalCode = $"EXT-{Guid.NewGuid():N}"[..20],
            FullName = "مشتری گیت تاریخی",
            Mobile = "09121234567",
            NationalId = "0072345453",
        };
        seed.Customers.Add(customer);
        seed.OrgSettings.Add(new OrgSettings
        {
            OrganizationId = fixture.AgencyAId,
            CustomerPortalEnabled = true,
            VerificationStartDate = verificationStartDate,
        });
        await seed.SaveChangesAsync();

        var client = _factory.CreateClient();
        var login = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        return (client, fixture, customer.Id, lineId);
    }

    /// <summary>Creates one installment policy through the real endpoint and reads the row back.</summary>
    private static async Task<Policy> CreateInstallmentAndReadAsync(
        HttpClient client, Guid agencyId, Guid customerId, Guid lineId, DateOnly issue, DateOnly start)
    {
        var created = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-{Guid.NewGuid():N}"[..16], lineId, customerId, null, null, null,
            Vehicle: new VehicleInput($"55ا{Random.Shared.Next(100, 999)}", null, null, null, null, null),
            Property: null,
            issue, start, start.AddYears(1),
            10_000_000m, 2_000_000m, null, null, false,
            PaymentType: "installment"));
        created.EnsureSuccessStatusCode();
        var result = (await created.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;

        await using var verify = TestDbContextFactory.Create();
        AgencyContext.Current = agencyId;
        return await verify.Policies.AsNoTracking().SingleAsync(p => p.Id == result.PolicyId);
    }

    [Fact]
    public async Task A_policy_dated_before_the_boundary_is_historical_and_skips_verification()
    {
        var boundary = new DateOnly(2026, 6, 1);
        var (client, fixture, customerId, lineId) = await SeedAsync(boundary);

        // Both IssueDate and StartDate predate the boundary → historical.
        var row = await CreateInstallmentAndReadAsync(
            client, fixture.AgencyAId, customerId, lineId,
            issue: new DateOnly(2026, 3, 1), start: new DateOnly(2026, 3, 1));

        Assert.True(row.IsInstallment);
        Assert.False(row.RequiresVerification);
        Assert.True(row.VerificationSkippedHistorical);
        // The switch-off marker and the historical marker are mutually exclusive reasons.
        Assert.False(row.VerificationBypassedByOwner);
    }

    [Fact]
    public async Task A_policy_dated_on_the_boundary_is_new_and_arms_verification()
    {
        var boundary = new DateOnly(2026, 6, 1);
        var (client, fixture, customerId, lineId) = await SeedAsync(boundary);

        // ON the boundary (not before) → new, full chain.
        var row = await CreateInstallmentAndReadAsync(
            client, fixture.AgencyAId, customerId, lineId,
            issue: boundary, start: boundary);

        Assert.True(row.IsInstallment);
        Assert.True(row.RequiresVerification);
        Assert.False(row.VerificationSkippedHistorical);
    }

    [Fact]
    public async Task A_policy_after_the_boundary_is_new_even_if_issue_date_is_old()
    {
        // StartDate 15 days after IssueDate stays inside PoliciesController's ±1-month guard, and the
        // boundary sits BETWEEN them, so the policy straddles it.
        var boundary = new DateOnly(2026, 4, 10);
        var (client, fixture, customerId, lineId) = await SeedAsync(boundary);

        // AND logic: IssueDate is old (before boundary) but StartDate is on/after it → the policy
        // straddles the boundary, so it is NEW. This is exactly the case OR-logic would wrongly pass.
        var row = await CreateInstallmentAndReadAsync(
            client, fixture.AgencyAId, customerId, lineId,
            issue: new DateOnly(2026, 4, 1), start: new DateOnly(2026, 4, 15));

        Assert.True(row.RequiresVerification);
        Assert.False(row.VerificationSkippedHistorical);
    }

    [Fact]
    public async Task With_no_boundary_set_every_installment_policy_is_subject_to_verification()
    {
        // Null boundary = unset = the pre-1.7.0 behavior: nothing is historical. IssueDate stays
        // inside PoliciesController's [today-1yr, today+2yr] window (a far-past date is rejected
        // there regardless of the gate, so use a recent one — the point is the ABSENT boundary).
        var (client, fixture, customerId, lineId) = await SeedAsync(verificationStartDate: null);
        var recent = IranClock.Today().AddDays(-10);

        var row = await CreateInstallmentAndReadAsync(
            client, fixture.AgencyAId, customerId, lineId,
            issue: recent, start: recent);

        Assert.True(row.RequiresVerification);
        Assert.False(row.VerificationSkippedHistorical);
    }

    [Fact]
    public async Task A_cash_policy_is_never_historical_even_when_dated_before_the_boundary()
    {
        var boundary = new DateOnly(2026, 6, 1);
        var (client, fixture, customerId, lineId) = await SeedAsync(boundary);

        // Cash skips verification by its own rule (never in the chain's scope) — it must NOT carry
        // the historical marker, which is reserved for installment policies that skip because of age.
        var created = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-{Guid.NewGuid():N}"[..16], lineId, customerId, null, null, null,
            Vehicle: new VehicleInput("55ب321", null, null, null, null, null),
            Property: null,
            new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 1), new DateOnly(2027, 3, 1),
            10_000_000m, 2_000_000m, null, null, false,
            PaymentType: "cash"));
        created.EnsureSuccessStatusCode();
        var result = (await created.Content.ReadFromJsonAsync<CreatePolicyResultDto>())!;

        await using var verify = TestDbContextFactory.Create();
        AgencyContext.Current = fixture.AgencyAId;
        var row = await verify.Policies.AsNoTracking().SingleAsync(p => p.Id == result.PolicyId);

        Assert.False(row.IsInstallment);
        Assert.False(row.RequiresVerification);
        Assert.False(row.VerificationSkippedHistorical);
        Assert.False(row.VerificationBypassedByOwner);
    }
}

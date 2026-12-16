using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Domain;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Endorsements;

/// <summary>
/// End-to-end over real HTTP: proves the endorsement endpoint is wired to the plan builder, the
/// Serializable save and the RLS/permission stack — not just that EndorsementCalculator is correct
/// in isolation.
/// </summary>
[Collection(TestCollections.Api3)]
public class EndorsementEndpointTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public EndorsementEndpointTests(Api3Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Endorsing_a_premium_increase_redistributes_the_open_installments_and_saves_the_row()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api3);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        var thirdPartyLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var policy = new Policy
        {
            AgencyId = fixture.AgencyAId,
            PolicyNumber = $"POL-{Guid.NewGuid():N}"[..16],
            InsuranceLineId = thirdPartyLineId,
            CustomerId = Guid.Empty,
            VehicleId = Guid.Empty,
            ContractName = "تجارت آفرینان تسنیم",
            IsInstallment = true,
            IssueDate = new DateOnly(2026, 3, 1),
            StartDate = new DateOnly(2026, 3, 1),
            EndDate = new DateOnly(2027, 3, 1),
            NetPremium = 10_000_000m,
            DownPayment = 0,
            InstallmentCount = 0,
        };

        AgencyContext.Current = fixture.AgencyAId;
        var customer = new Customer { AgencyId = fixture.AgencyAId, ExternalCode = "EXT-END", FullName = "مشتری الحاقیه" };
        var vehicle = new Vehicle { AgencyId = fixture.AgencyAId, Plate = "33ج333" };
        seedContext.Customers.Add(customer);
        seedContext.Vehicles.Add(vehicle);
        await seedContext.SaveChangesAsync();
        policy.CustomerId = customer.Id;
        policy.VehicleId = vehicle.Id;
        seedContext.Policies.Add(policy);
        await seedContext.SaveChangesAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var scheduleResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.Id}/schedule", new ScheduleRequest(0m, 5));
        scheduleResponse.EnsureSuccessStatusCode();

        var previewResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.Id}/endorsements/preview",
            new CreateEndorsementRequest(
                "PremiumIncrease", policy.IssueDate, null, 2_000_000m, 0m, 0m, true, "افزایش پوشش"));
        previewResponse.EnsureSuccessStatusCode();
        var preview = await previewResponse.Content.ReadFromJsonAsync<EndorsementResultDto>();

        Assert.NotNull(preview);
        Assert.Equal("POL", preview!.EndorsementNo[..3]);
        Assert.EndsWith("/01", preview.EndorsementNo);
        Assert.Equal(10_000_000m, preview.Before.TotalReceivable);
        Assert.Equal(12_000_000m, preview.After.TotalReceivable);
        Assert.Equal(5, preview.Installments.Count);
        Assert.All(preview.Installments, line => Assert.Equal(2_400_000m, line.AmountAfter));
        Assert.Equal(Guid.Empty, preview.Id);

        var saveResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.Id}/endorsements",
            new CreateEndorsementRequest(
                "PremiumIncrease", policy.IssueDate, null, 2_000_000m, 0m, 0m, true, "افزایش پوشش"));
        saveResponse.EnsureSuccessStatusCode();
        var saved = await saveResponse.Content.ReadFromJsonAsync<EndorsementResultDto>();
        Assert.NotNull(saved);
        Assert.NotEqual(Guid.Empty, saved!.Id);

        AgencyContext.Current = fixture.AgencyAId;
        var persisted = await seedContext.Endorsements.AsNoTracking().SingleAsync(e => e.PolicyId == policy.Id);
        Assert.Equal(saved.Id, persisted.Id);
        Assert.Equal(2_000_000m, persisted.PremiumDelta);
        Assert.Equal(0m, persisted.LeviesDelta);

        var storedPolicy = await seedContext.Policies.AsNoTracking().SingleAsync(p => p.Id == policy.Id);
        Assert.Equal(12_000_000m, storedPolicy.NetPremium);

        var amounts = await seedContext.Installments.AsNoTracking()
            .Where(i => i.PolicyId == policy.Id)
            .OrderBy(i => i.SeqNo)
            .Select(i => i.Amount)
            .ToListAsync();
        Assert.Equal(5, amounts.Count);
        Assert.All(amounts, amount => Assert.Equal(2_400_000m, amount));
        Assert.Equal(12_000_000m, amounts.Sum());
    }
}

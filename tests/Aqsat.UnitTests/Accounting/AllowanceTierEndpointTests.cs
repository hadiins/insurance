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
/// The allowance ladder («ذخیرهٔ پله‌ای») is a dated policy: the endpoint must refuse a ladder
/// that never reaches 100%, one that credits a provision back, and a second version on a day
/// that already has one — otherwise the version chosen for one installment becomes ambiguous.
/// Each case writes nothing except the valid one, which starts in 2035 so no existing report or
/// other test in this collection is affected (a ladder with no version in force at a deadline
/// leaves the classic 100% rule alone).
/// </summary>
[Collection(TestCollections.Api2)]
public class AllowanceTierEndpointTests
{
    private static readonly DateOnly FutureStart = new(2035, 1, 1);

    private readonly WebApplicationFactory<Program> _factory;

    public AllowanceTierEndpointTests(Api2Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task A_ladder_that_never_reaches_100_percent_is_rejected()
    {
        var (_, _, client) = await AuthenticateAsync();

        var response = await client.PutAsJsonAsync("/api/settings/allowance-tiers",
            new SetAllowanceLadderRequest(FutureStart, [new(30, 10m), new(60, 50m)]));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_ladder_that_credits_a_provision_back_is_rejected()
    {
        var (_, _, client) = await AuthenticateAsync();

        var response = await client.PutAsJsonAsync("/api/settings/allowance-tiers",
            new SetAllowanceLadderRequest(FutureStart, [new(30, 50m), new(60, 20m), new(90, 100m)]));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_second_version_on_a_day_that_already_has_one_is_rejected()
    {
        var (_, _, client) = await AuthenticateAsync();
        var ladder = new SetAllowanceLadderRequest(FutureStart, [new(30, 100m)]);

        (await client.PutAsJsonAsync("/api/settings/allowance-tiers", ladder)).EnsureSuccessStatusCode();
        var duplicate = await client.PutAsJsonAsync("/api/settings/allowance-tiers", ladder);

        // Versioned, never edited: two sets for one day make the version of an installment ambiguous.
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, duplicate.StatusCode);
    }

    [Fact]
    public async Task A_valid_ladder_is_listed_with_all_its_rungs()
    {
        var (_, _, client) = await AuthenticateAsync();

        var start = FutureStart.AddDays(5);
        var response = await client.PutAsJsonAsync("/api/settings/allowance-tiers",
            new SetAllowanceLadderRequest(start, [new(30, 10m), new(60, 30m), new(90, 50m), new(120, 100m)]));
        response.EnsureSuccessStatusCode();

        var listed = await client.GetFromJsonAsync<List<AllowanceTierDto>>("/api/settings/allowance-tiers");

        Assert.Equal(4, listed!.Count(t => t.EffectiveFrom == start));
        Assert.Equal([10m, 30m, 50m, 100m], listed!.Where(t => t.EffectiveFrom == start).Select(t => t.Percent));
    }

    private async Task<(DevSeeder.SeededAuthFixture Fixture, AppDbContext SeedContext, HttpClient Client)> AuthenticateAsync()
    {
        var seedContext = TestDbContextFactory.Create(TestCollections.Api2);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        AgencyContext.Current = fixture.AgencyAId;
        return (fixture, seedContext, client);
    }
}

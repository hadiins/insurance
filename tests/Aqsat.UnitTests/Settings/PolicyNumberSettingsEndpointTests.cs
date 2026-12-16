using System.Net;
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

namespace Aqsat.UnitTests.Settings;

/// <summary>docs/TASK-24-POLICY-NUMBER.md §7 — settings ← line-code mapping and the tunable parts
/// of the number format, plus §4.3's service-layer lock on AgencyCode.</summary>
[Collection(TestCollections.Api1)]
public class PolicyNumberSettingsEndpointTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public PolicyNumberSettingsEndpointTests(Api1Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Line_codes_are_lazily_seeded_with_parsian_defaults()
    {
        var (client, _) = await SeedAsync();

        var codes = await client.GetFromJsonAsync<List<InsuranceLineCodeDto>>("/api/settings/policy-number/line-codes");

        Assert.NotNull(codes);
        Assert.Contains(codes!, c => c.Code == "1110");
    }

    [Fact]
    public async Task A_code_already_used_by_another_line_is_rejected()
    {
        var (client, fixture) = await SeedAsync();

        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var atashLineId = await seedContext.InsuranceLines.Where(l => l.Code == "ATASH").Select(l => l.Id).FirstAsync();

        var response = await client.PostAsJsonAsync(
            "/api/settings/policy-number/line-codes", new CreateInsuranceLineCodeRequest(atashLineId, "1110"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        _ = fixture;
    }

    /// <summary>«حذف» روی یک کد پیش‌فرض باید واقعاً حذف باشد. The list endpoint lazily re-seeds
    /// Parsian's defaults on every read, and it used to check only non-deleted rows — so a deleted
    /// default came straight back (and, with the parallel format request seeding at the same time,
    /// the duplicate insert surfaced as «خطای غیرمنتظره در سرور رخ داده است»). A deleted row must
    /// stay deleted, a second delete is a plain 404, and re-adding the same code by hand still works
    /// because the unique indexes ignore soft-deleted rows.</summary>
    [Fact]
    public async Task Deleting_a_seeded_code_removes_it_for_good_and_does_not_turn_the_next_read_into_a_500()
    {
        var (client, _) = await SeedAsync();

        var codes = await client.GetFromJsonAsync<List<InsuranceLineCodeDto>>("/api/settings/policy-number/line-codes");
        var seeded = codes!.Single(c => c.Code == "1110");

        var deleted = await client.DeleteAsync($"/api/settings/policy-number/line-codes/{seeded.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        // Both requests the settings page fires after a delete must stay 200 and the row must stay gone.
        var afterDelete = await client.GetFromJsonAsync<List<InsuranceLineCodeDto>>("/api/settings/policy-number/line-codes");
        Assert.DoesNotContain(afterDelete!, c => c.Code == "1110");
        var format = await client.GetFromJsonAsync<PolicyNumberFormatDto>("/api/settings/policy-number/format");
        Assert.NotNull(format);

        var again = await client.DeleteAsync($"/api/settings/policy-number/line-codes/{seeded.Id}");
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);

        // Re-adding the same code to the same line is the agency's own choice and must be allowed.
        var readd = await client.PostAsJsonAsync(
            "/api/settings/policy-number/line-codes", new CreateInsuranceLineCodeRequest(seeded.InsuranceLineId, "1110"));
        Assert.Equal(HttpStatusCode.OK, readd.StatusCode);
        var afterReadd = await client.GetFromJsonAsync<List<InsuranceLineCodeDto>>("/api/settings/policy-number/line-codes");
        Assert.Contains(afterReadd!, c => c.Code == "1110" && c.InsuranceLineId == seeded.InsuranceLineId);
    }

    [Fact]
    public async Task Format_updates_persist_and_reread_reflects_them()
    {
        var (client, _) = await SeedAsync();

        var updateResponse = await client.PutAsJsonAsync(
            "/api/settings/policy-number/format",
            new UpdatePolicyNumberFormatRequest("-", 4, 6, 4, 7, true));
        updateResponse.EnsureSuccessStatusCode();
        var updated = await updateResponse.Content.ReadFromJsonAsync<PolicyNumberFormatDto>();
        Assert.Equal("-", updated!.Separator);
        Assert.Equal(4, updated.YearDigits);
        Assert.Equal(7, updated.SerialLength);

        var reread = await client.GetFromJsonAsync<PolicyNumberFormatDto>("/api/settings/policy-number/format");
        Assert.Equal("-", reread!.Separator);
        Assert.Equal(7, reread.SerialLength);
    }

    [Fact]
    public async Task Agency_code_locks_after_the_first_policy_exists()
    {
        var (client, fixture) = await SeedAsync();

        var firstSet = await client.PutAsJsonAsync("/api/settings/agency/agency-code", new UpdateAgencyCodeRequest("576210"));
        firstSet.EnsureSuccessStatusCode();
        var afterFirstSet = await firstSet.Content.ReadFromJsonAsync<AgencySettingsDto>();
        Assert.False(afterFirstSet!.AgencyCodeLocked);

        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var lineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var createPolicy = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-LOCK-{Guid.NewGuid():N}"[..16], lineId, null, "مشتری قفل", null, null,
            Vehicle: new VehicleInput("۹۹و۹۹۹", null, null, null, null, null), Property: null,
            new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1),
            9_000_000m, 0m, null, null, false));
        createPolicy.EnsureSuccessStatusCode();

        var settingsAfterPolicy = await client.GetFromJsonAsync<AgencySettingsDto>("/api/settings/agency");
        Assert.True(settingsAfterPolicy!.AgencyCodeLocked);

        var secondAttempt = await client.PutAsJsonAsync("/api/settings/agency/agency-code", new UpdateAgencyCodeRequest("999999"));
        Assert.Equal(HttpStatusCode.BadRequest, secondAttempt.StatusCode);
        _ = fixture;
    }

    /// <summary>ثالث has one code, but بدنه/آتش‌سوزی have several coverage types — the settings page
    /// must accept a second code for the same line, keep titles apart, and still enforce a single
    /// preselected (پیش‌فرض) code per line.</summary>
    [Fact]
    public async Task A_line_accepts_several_codes_with_one_default()
    {
        var (client, _) = await SeedAsync();

        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var bodyLineId = await seedContext.InsuranceLines.Where(l => l.Code == "BADANEH").Select(l => l.Id).FirstAsync();

        var created = await client.PostAsJsonAsync(
            "/api/settings/policy-number/line-codes",
            new CreateInsuranceLineCodeRequest(bodyLineId, "1121", "بدنه — خودرو صفر", IsDefault: false));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var createdDto = await created.Content.ReadFromJsonAsync<InsuranceLineCodeDto>();
        Assert.Equal("1121", createdDto!.Code);
        Assert.False(createdDto.IsDefault);

        var codes = await client.GetFromJsonAsync<List<InsuranceLineCodeDto>>("/api/settings/policy-number/line-codes");
        var bodyCodes = codes!.Where(c => c.InsuranceLineId == bodyLineId).ToList();
        Assert.Equal(2, bodyCodes.Count);
        Assert.Single(bodyCodes, c => c.IsDefault);
        Assert.Contains(bodyCodes, c => c.Code == "1121" && c.Title == "بدنه — خودرو صفر");

        // Promoting the new code moves the default flag instead of adding a second one.
        var promoted = await client.PutAsJsonAsync(
            $"/api/settings/policy-number/line-codes/{createdDto.Id}",
            new UpdateInsuranceLineCodeRequest("1121", true, "بدنه — خودرو صفر", IsDefault: true));
        promoted.EnsureSuccessStatusCode();

        var afterPromote = await client.GetFromJsonAsync<List<InsuranceLineCodeDto>>("/api/settings/policy-number/line-codes");
        var defaults = afterPromote!.Where(c => c.InsuranceLineId == bodyLineId && c.IsDefault).ToList();
        Assert.Single(defaults);
        Assert.Equal("1121", defaults[0].Code);
    }

    /// <summary>Deleting a code that issued policies still reference would erase the only mapping
    /// from those numbers back to a line — the API refuses and asks for disable instead.</summary>
    [Fact]
    public async Task A_code_used_by_an_issued_policy_is_not_deleted()
    {
        var (client, _) = await SeedAsync();

        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var thirdPartyLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var createPolicy = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            "1110/576210/405/000001", thirdPartyLineId, null, "مشتری حذف کد", null, null,
            Vehicle: new VehicleInput("۹۹و۹۹۹", null, null, null, null, null), Property: null,
            new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 1), new DateOnly(2027, 1, 1),
            9_000_000m, 0m, null, null, false));
        createPolicy.EnsureSuccessStatusCode();

        var codes = await client.GetFromJsonAsync<List<InsuranceLineCodeDto>>("/api/settings/policy-number/line-codes");
        var used = codes!.Single(c => c.Code == "1110");
        Assert.Equal(1, used.UsageCount);

        var deleted = await client.DeleteAsync($"/api/settings/policy-number/line-codes/{used.Id}");
        Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);

        var stillThere = await client.GetFromJsonAsync<List<InsuranceLineCodeDto>>("/api/settings/policy-number/line-codes");
        Assert.Contains(stillThere!, c => c.Code == "1110");

        // Disabling is the allowed way out and hides the code from the issuance form.
        var disabled = await client.PutAsJsonAsync(
            $"/api/settings/policy-number/line-codes/{used.Id}",
            new UpdateInsuranceLineCodeRequest("1110", false, used.Title, used.IsDefault));
        disabled.EnsureSuccessStatusCode();
        var afterDisable = await client.GetFromJsonAsync<List<InsuranceLineCodeDto>>("/api/settings/policy-number/line-codes");
        Assert.False(afterDisable!.Single(c => c.Code == "1110").IsActive);
    }

    private async Task<(HttpClient Client, DevSeeder.SeededAuthFixture Fixture)> SeedAsync()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());
        return (client, fixture);
    }
}

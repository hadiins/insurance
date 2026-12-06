using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Application.Common;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Commission;

/// <summary>
/// Policy marketer assignment (PUT /api/policies/{id}/marketer): a scheduled policy's commission
/// ledger must follow the marketer, unpaid slices are re-derived at the new rate, clearing the
/// marketer forfeits them instead of leaving payable money behind, re-assigning revives them, and
/// a paid slice freezes the assignment entirely.
/// </summary>
[Collection(TestCollections.Api2)]
public class PolicyMarketerAssignmentEndpointTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public PolicyMarketerAssignmentEndpointTests(Api2Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Reassigning_rebuilds_the_ledger_at_the_new_rate_forfeits_on_clear_revives_and_paid_blocks()
    {
        await using var seedContext = TestDbContextFactory.Create(TestCollections.Api2);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);
        AgencyContext.Current = fixture.AgencyAId;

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

        var firstMarketerResponse = await client.PostAsJsonAsync(
            "/api/marketers", new CreateMarketerRequest("بازاریاب اول", "09121110001", null, "Independent", null));
        firstMarketerResponse.EnsureSuccessStatusCode();
        var firstMarketer = await firstMarketerResponse.Content.ReadFromJsonAsync<MarketerDto>();

        var secondMarketerResponse = await client.PostAsJsonAsync(
            "/api/marketers", new CreateMarketerRequest("بازاریاب دوم", "09121110002", null, "Independent", null));
        secondMarketerResponse.EnsureSuccessStatusCode();
        var secondMarketer = await secondMarketerResponse.Content.ReadFromJsonAsync<MarketerDto>();

        (await client.PostAsJsonAsync(
            $"/api/marketers/{firstMarketer!.Id}/rates",
            new SetMarketerRateRequest(salisLineId, 10m, today.AddDays(-15)))).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(
            $"/api/marketers/{secondMarketer!.Id}/rates",
            new SetMarketerRateRequest(salisLineId, 20m, today.AddDays(-15)))).EnsureSuccessStatusCode();

        var issueDate = today.AddDays(-10);
        var policyResponse = await client.PostAsJsonAsync("/api/policies", new CreatePolicyRequest(
            $"POL-ASG-{Guid.NewGuid():N}"[..16], salisLineId, null, "مشتری تخصیص بازاریاب", null, null,
            Vehicle: new VehicleInput("۱۲ب۴۵۶", null, null, null, null, null),
            Property: null,
            issueDate, issueDate, issueDate.AddYears(1),
            10_000_000m, 0m, firstMarketer.Id, null, false));
        policyResponse.EnsureSuccessStatusCode();
        var policy = await policyResponse.Content.ReadFromJsonAsync<CreatePolicyResultDto>();

        (await client.PostAsJsonAsync(
            $"/api/policies/{policy!.PolicyId}/schedule", new ScheduleRequest(1_000_000m, 3)))
            .EnsureSuccessStatusCode();

        // 1 down-payment + 3 installment slices at marketer 1's 10% = 1,000,000.
        var firstLedger = await client.GetFromJsonAsync<CommissionSummaryDto>(
            $"/api/marketers/{firstMarketer.Id}/commissions");
        Assert.Equal(4, firstLedger!.Entries.Count);
        Assert.Equal(1_000_000m, firstLedger.Pending + firstLedger.Payable + firstLedger.Paid);

        // policyId makes the picker resolve the rate effective on the policy's issue date.
        var options = await client.GetFromJsonAsync<List<MarketerOptionDto>>(
            $"/api/policies/marketer-options?policyId={policy.PolicyId}");
        Assert.Contains(options!, o => o.Id == firstMarketer.Id && o.RatePercent == 10m);

        var reassign = await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/marketer", new SetPolicyMarketerRequest(secondMarketer.Id));
        Assert.Equal(HttpStatusCode.NoContent, reassign.StatusCode);

        var firstAfter = await client.GetFromJsonAsync<CommissionSummaryDto>(
            $"/api/marketers/{firstMarketer.Id}/commissions");
        Assert.Empty(firstAfter!.Entries);

        // Reassignment locks TODAY's rate (a correction acts now), so 20% of the premium.
        var secondAfter = await client.GetFromJsonAsync<CommissionSummaryDto>(
            $"/api/marketers/{secondMarketer.Id}/commissions");
        Assert.Equal(4, secondAfter!.Entries.Count);
        Assert.Equal(2_000_000m, secondAfter.Pending + secondAfter.Payable + secondAfter.Paid);

        // Clearing the marketer forfeits every unpaid slice — never leaves payable money behind.
        var clear = await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/marketer", new SetPolicyMarketerRequest(null));
        Assert.Equal(HttpStatusCode.NoContent, clear.StatusCode);

        var afterClear = await client.GetFromJsonAsync<CommissionSummaryDto>(
            $"/api/marketers/{secondMarketer.Id}/commissions");
        Assert.Equal(4, afterClear!.Entries.Count);
        Assert.Equal(0m, afterClear.Pending + afterClear.Payable + afterClear.Paid);
        Assert.All(afterClear.Entries, e => Assert.Equal("Forfeited", e.Status));

        // Re-assigning the same marketer is the way back: unpaid slices become Pending again.
        var revive = await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/marketer", new SetPolicyMarketerRequest(secondMarketer.Id));
        Assert.Equal(HttpStatusCode.NoContent, revive.StatusCode);

        var afterRevive = await client.GetFromJsonAsync<CommissionSummaryDto>(
            $"/api/marketers/{secondMarketer.Id}/commissions");
        Assert.Equal(2_000_000m, afterRevive!.Pending + afterRevive.Payable + afterRevive.Paid);
        Assert.All(afterRevive.Entries, e => Assert.Equal("Pending", e.Status));

        // Once any slice is paid out, reassignment is refused and the assignment stays put.
        AgencyContext.Current = fixture.AgencyAId;
        var paidEntry = await seedContext.CommissionEntries
            .Where(c => c.PolicyId == policy.PolicyId && c.MarketerId == secondMarketer.Id)
            .OrderBy(c => c.InstallmentId)
            .FirstAsync();
        paidEntry.Status = CommissionStatus.Paid;
        await seedContext.SaveChangesAsync();

        var blocked = await client.PutAsJsonAsync(
            $"/api/policies/{policy.PolicyId}/marketer", new SetPolicyMarketerRequest(firstMarketer.Id));
        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);

        var storedPolicy = await seedContext.Policies.AsNoTracking()
            .FirstAsync(p => p.Id == policy.PolicyId);
        Assert.Equal(secondMarketer.Id, storedPolicy.MarketerId!.Value);
    }
}

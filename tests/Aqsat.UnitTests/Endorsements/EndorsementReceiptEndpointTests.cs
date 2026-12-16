using System.Net.Http.Headers;
using System.Net.Http.Json;
using Aqsat.Api.Contracts;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Endorsements;

/// <summary>
/// «دریافت بر مبنای مانده» over real HTTP: the endorsement receipt is capped by what the document
/// still owes, the cap holds under a second attempt, and the full-policy commission slice follows
/// the money proportionally instead of flipping all-or-nothing.
/// </summary>
[Collection(TestCollections.Api3)]
public class EndorsementReceiptEndpointTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public EndorsementReceiptEndpointTests(Api3Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Receipt_is_capped_by_the_document_and_releases_commission_proportionally()
    {
        var seedContext = TestDbContextFactory.Create(TestCollections.Api3);
        var fixture = await DevSeeder.SeedAuthFixtureAsync(seedContext);
        await InsuranceLineSeeder.EnsureSeededAsync(seedContext);

        var salisLineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        AgencyContext.Current = fixture.AgencyAId;
        var today = IranClock.Today();
        var customer = new Customer
        {
            AgencyId = fixture.AgencyAId,
            ExternalCode = $"EXT-ER-{Guid.NewGuid():N}"[..12],
            FullName = "مشتری دریافت الحاقیه",
        };
        var vehicle = new Vehicle { AgencyId = fixture.AgencyAId, Plate = "77ز777" };
        seedContext.Customers.Add(customer);
        seedContext.Vehicles.Add(vehicle);
        await seedContext.SaveChangesAsync();

        var policy = new Policy
        {
            AgencyId = fixture.AgencyAId,
            PolicyNumber = $"POL-ER-{Guid.NewGuid():N}"[..16],
            InsuranceLineId = salisLineId,
            CustomerId = customer.Id,
            VehicleId = vehicle.Id,
            ContractName = "شرکت بیمهٔ آزمایشی",
            IsInstallment = false,
            IssueDate = today,
            StartDate = today,
            EndDate = today.AddYears(1),
            NetPremium = 10_000_000m,
            DownPayment = 0,
            InstallmentCount = 0,
            AgencyCommissionPercent = 8m,
            Status = PolicyStatus.Active,
        };
        seedContext.Policies.Add(policy);
        await seedContext.SaveChangesAsync();

        var client = _factory.CreateClient();
        var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(fixture.DualAgencyManagerMobile, DevSeeder.SeededUserPassword));
        loginResponse.EnsureSuccessStatusCode();
        var token = (await loginResponse.Content.ReadFromJsonAsync<LoginResponse>())!.Token;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.DefaultRequestHeaders.Add("X-Organization-Id", fixture.AgencyAId.ToString());

        var fullPay = await client.PostAsJsonAsync(
            $"/api/policies/{policy.Id}/record-full-payment",
            new RecordFullPaymentRequest(10_000_000m, today, "نقدی", null));
        fullPay.EnsureSuccessStatusCode();

        var endorsementResponse = await client.PostAsJsonAsync(
            $"/api/policies/{policy.Id}/endorsements",
            new CreateEndorsementRequest(
                "PremiumIncrease", today, null, 2_500_000m, 0m, 0m, false, "افزایش پوشش"));
        endorsementResponse.EnsureSuccessStatusCode();
        var endorsement = await endorsementResponse.Content.ReadFromJsonAsync<EndorsementResultDto>();
        Assert.NotNull(endorsement);

        AgencyContext.Current = fixture.AgencyAId;
        var storedPolicy = await seedContext.Policies.AsNoTracking().SingleAsync(p => p.Id == policy.Id);
        Assert.Equal(12_500_000m, storedPolicy.TotalReceivable);

        // 8% of the NEW premium — the endorsement no longer leaves the slice on the old base — and
        // only the collected share (10 of 12.5 million) is released.
        var entryAfterEndorsement = await seedContext.AgencyCommissionEntries.AsNoTracking()
            .SingleAsync(e => e.PolicyId == policy.Id && e.IsFullPolicySlice);
        Assert.Equal(1_000_000m, entryAfterEndorsement.Amount);
        Assert.Equal(800_000m, entryAfterEndorsement.ReleasedAmount);
        Assert.Equal(CommissionStatus.Payable, entryAfterEndorsement.Status);

        // Over the document's remaining 2.5 million: refused, nothing written.
        var overCap = await client.PostAsJsonAsync(
            $"/api/policies/{policy.Id}/endorsement-receipts",
            new ReceiveEndorsementPaymentRequest(3_000_000m, today, "نقدی", null, endorsement!.Id));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, overCap.StatusCode);

        // Partial receipt: 2 million of the 2.5 million document, commission release follows.
        var partial = await client.PostAsJsonAsync(
            $"/api/policies/{policy.Id}/endorsement-receipts",
            new ReceiveEndorsementPaymentRequest(2_000_000m, today, "نقدی", null, endorsement.Id));
        partial.EnsureSuccessStatusCode();
        var partialResult = await partial.Content.ReadFromJsonAsync<ReceiveEndorsementPaymentResultDto>();
        Assert.NotNull(partialResult);
        Assert.Equal(500_000m, partialResult!.EndorsementRemaining);
        Assert.Equal(960_000m, partialResult.ReleasedCommission); // 1,000,000 × 12 / 12.5

        var receipt = await seedContext.Payments.AsNoTracking()
            .SingleAsync(p => p.EndorsementId == endorsement.Id);
        Assert.Equal(2_000_000m, receipt.Amount);
        Assert.Equal(policy.Id, receipt.InstallmentIdHint);

        // The last 500,000 closes the document and releases the whole slice.
        var closing = await client.PostAsJsonAsync(
            $"/api/policies/{policy.Id}/endorsement-receipts",
            new ReceiveEndorsementPaymentRequest(500_000m, today, "نقدی", null, endorsement.Id));
        closing.EnsureSuccessStatusCode();
        var closingResult = await closing.Content.ReadFromJsonAsync<ReceiveEndorsementPaymentResultDto>();
        Assert.Equal(0m, closingResult!.EndorsementRemaining);
        Assert.Equal(1_000_000m, closingResult.ReleasedCommission);

        var entryAfterCollection = await seedContext.AgencyCommissionEntries.AsNoTracking()
            .SingleAsync(e => e.PolicyId == policy.Id && e.IsFullPolicySlice);
        Assert.Equal(1_000_000m, entryAfterCollection.ReleasedAmount);

        // Nothing left on the policy either.
        var extra = await client.PostAsJsonAsync(
            $"/api/policies/{policy.Id}/endorsement-receipts",
            new ReceiveEndorsementPaymentRequest(1m, today, "نقدی", null, endorsement.Id));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, extra.StatusCode);
    }
}

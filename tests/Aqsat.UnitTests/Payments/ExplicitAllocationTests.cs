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

namespace Aqsat.UnitTests.Payments;

/// <summary>
/// The server's default allocation walks the unsettled installments of the hinted installment's
/// OWN policy, oldest due date first. It must never spill into an older policy of the same
/// customer; explicit allocations remain the way to split a single receipt across policies.
/// These tests pin the policy-scoped default and the exact allocation override.
/// </summary>
[Collection(TestCollections.Api1)]
public class ExplicitAllocationTests
{
    private readonly WebApplicationFactory<Program> _factory;

    public ExplicitAllocationTests(Api1Factory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Default_allocation_stays_within_the_selected_policy()
    {
        var (fixture, seedContext, client) = await SeedAsync();
        var older = await SeedPolicyAsync(seedContext, fixture.AgencyAId, "POL-OLDER", [500_000m], monthsFromToday: -2);
        // Both policies belong to the same customer.
        var target = await SeedPolicyAsync(seedContext, fixture.AgencyAId, "POL-TARGET", [1_000_000m, 1_000_000m], monthsFromToday: 1, customerId: older.CustomerId);

        var response = await client.PostAsJsonAsync("/api/payments", new RecordPaymentRequest(
            target.Installments[0].Id, 2_000_000m, IranClock.Today(), "نقدی", null));
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<PaymentResultDto>();

        Assert.NotNull(result);
        Assert.Equal(0m, result!.UnallocatedAmount);
        Assert.Equal(2, result.Allocations.Count);
        Assert.All(result.Allocations, a => Assert.Contains(a.InstallmentId, target.Installments.Select(i => i.Id)));
        Assert.DoesNotContain(result.Allocations, a => a.InstallmentId == older.Installments[0].Id);

        AgencyContext.Current = fixture.AgencyAId;
        var seeded = await seedContext.Installments.AsNoTracking()
            .Where(i => target.Installments.Select(t => t.Id).Contains(i.Id) || older.Installments.Select(o => o.Id).Contains(i.Id))
            .ToListAsync();
        Assert.All(target.Installments, t =>
            Assert.Equal(InstallmentStatus.Settled, seeded.Single(i => i.Id == t.Id).Status));
        Assert.Equal(InstallmentStatus.Unpaid, seeded.Single(i => i.Id == older.Installments[0].Id).Status);
    }

    [Fact]
    public async Task Default_partial_allocation_orders_oldest_due_first_within_the_selected_policy()
    {
        var (fixture, seedContext, client) = await SeedAsync();
        var older = await SeedPolicyAsync(seedContext, fixture.AgencyAId, "POL-OLDER-PART", [500_000m], monthsFromToday: -2);
        var target = await SeedPolicyAsync(seedContext, fixture.AgencyAId, "POL-TARGET-PART", [1_000_000m, 1_000_000m], monthsFromToday: 1, customerId: older.CustomerId);

        var response = await client.PostAsJsonAsync("/api/payments", new RecordPaymentRequest(
            target.Installments[1].Id, 1_200_000m, IranClock.Today(), "نقدی", null));
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<PaymentResultDto>();

        Assert.NotNull(result);
        Assert.Equal(0m, result!.UnallocatedAmount);
        Assert.Collection(result.Allocations,
            first =>
            {
                Assert.Equal(target.Installments[0].Id, first.InstallmentId);
                Assert.Equal(1_000_000m, first.Amount);
            },
            second =>
            {
                Assert.Equal(target.Installments[1].Id, second.InstallmentId);
                Assert.Equal(200_000m, second.Amount);
            });

        AgencyContext.Current = fixture.AgencyAId;
        var seeded = await seedContext.Installments.AsNoTracking()
            .Where(i => target.Installments.Select(t => t.Id).Contains(i.Id) || older.Installments.Select(o => o.Id).Contains(i.Id))
            .ToListAsync();
        Assert.Equal(InstallmentStatus.Settled, seeded.Single(i => i.Id == target.Installments[0].Id).Status);
        Assert.Equal(InstallmentStatus.Partial, seeded.Single(i => i.Id == target.Installments[1].Id).Status);
        Assert.Equal(InstallmentStatus.Unpaid, seeded.Single(i => i.Id == older.Installments[0].Id).Status);
    }

    [Fact]
    public async Task Explicit_allocations_settle_every_target_installment_and_leave_the_sibling_policy_alone()
    {
        var (fixture, seedContext, client) = await SeedAsync();
        var older = await SeedPolicyAsync(seedContext, fixture.AgencyAId, "POL-OLDER2", [500_000m], monthsFromToday: -2);
        var target = await SeedPolicyAsync(seedContext, fixture.AgencyAId, "POL-TARGET2", [1_000_000m, 1_000_000m], monthsFromToday: 1, customerId: older.CustomerId);

        var allocations = target.Installments
            .Select(i => new AllocationLineRequest(i.Id, i.Balance))
            .ToList();
        var total = target.Installments.Sum(i => i.Balance);

        var response = await client.PostAsJsonAsync("/api/payments", new RecordPaymentRequest(
            target.Installments[0].Id, total, IranClock.Today(), "نقدی", null, allocations));
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<PaymentResultDto>();

        Assert.NotNull(result);
        Assert.Equal(0m, result!.UnallocatedAmount);
        Assert.Equal(2, result.Allocations.Count);
        Assert.All(result.Allocations, a => Assert.Contains(a.InstallmentId, target.Installments.Select(i => i.Id)));

        AgencyContext.Current = fixture.AgencyAId;
        var seeded = await seedContext.Installments.AsNoTracking()
            .Where(i => target.Installments.Select(t => t.Id).Contains(i.Id) || older.Installments.Select(o => o.Id).Contains(i.Id))
            .ToListAsync();
        Assert.All(target.Installments, t =>
            Assert.Equal(InstallmentStatus.Settled, seeded.Single(i => i.Id == t.Id).Status));
        Assert.Equal(InstallmentStatus.Unpaid, seeded.Single(i => i.Id == older.Installments[0].Id).Status);
    }

    [Fact]
    public async Task Bulk_items_with_explicit_allocations_pay_only_the_selected_installments()
    {
        var (fixture, seedContext, client) = await SeedAsync();
        var older = await SeedPolicyAsync(seedContext, fixture.AgencyAId, "POL-OLDER3", [500_000m], monthsFromToday: -2);
        var target = await SeedPolicyAsync(seedContext, fixture.AgencyAId, "POL-TARGET3", [1_000_000m, 1_000_000m], monthsFromToday: 1, customerId: older.CustomerId);

        var today = IranClock.Today();
        var items = target.Installments.Select(i => new RecordPaymentRequest(
            i.Id, i.Balance, today, "نقدی", null,
            [new AllocationLineRequest(i.Id, i.Balance)])).ToList();

        var response = await client.PostAsJsonAsync("/api/payments/batch", items);
        response.EnsureSuccessStatusCode();
        var results = await response.Content.ReadFromJsonAsync<List<BatchPaymentResultItem>>();

        Assert.NotNull(results);
        Assert.Equal(2, results!.Count);
        Assert.All(results, r => Assert.Null(r.Error));

        AgencyContext.Current = fixture.AgencyAId;
        var seeded = await seedContext.Installments.AsNoTracking()
            .Where(i => target.Installments.Select(t => t.Id).Contains(i.Id) || older.Installments.Select(o => o.Id).Contains(i.Id))
            .ToListAsync();
        Assert.All(target.Installments, t =>
            Assert.Equal(InstallmentStatus.Settled, seeded.Single(i => i.Id == t.Id).Status));
        Assert.Equal(InstallmentStatus.Unpaid, seeded.Single(i => i.Id == older.Installments[0].Id).Status);
    }

    private async Task<(DevSeeder.SeededAuthFixture Fixture, AppDbContext SeedContext, HttpClient Client)> SeedAsync()
    {
        var seedContext = TestDbContextFactory.Create(TestCollections.Api1);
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

    private static int plateCounter;

    private static async Task<(Policy Policy, List<Installment> Installments, Guid CustomerId)> SeedPolicyAsync(
        AppDbContext seedContext, Guid agencyId, string prefix, IReadOnlyList<decimal> amounts, int monthsFromToday,
        Guid? customerId = null)
    {
        AgencyContext.Current = agencyId;
        var today = IranClock.Today();
        var lineId = await seedContext.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var customer = customerId is null
            ? new Customer
            {
                AgencyId = agencyId,
                ExternalCode = $"EXT-{Guid.NewGuid():N}"[..12],
                FullName = "مشتری تخصیص صریح",
            }
            : new Customer { Id = customerId.Value };
        var vehicle = new Vehicle { AgencyId = agencyId, Plate = $"55د{Interlocked.Increment(ref plateCounter) % 1000:000}" };
        if (customerId is null)
        {
            seedContext.Customers.Add(customer);
        }
        seedContext.Vehicles.Add(vehicle);
        await seedContext.SaveChangesAsync();
        var resolvedCustomerId = customerId ?? customer.Id;

        var policy = new Policy
        {
            AgencyId = agencyId,
            PolicyNumber = $"{prefix}-{Guid.NewGuid():N}"[..16],
            InsuranceLineId = lineId,
            CustomerId = resolvedCustomerId,
            VehicleId = vehicle.Id,
            ContractName = "تجارت آفرینان تسنیم",
            IsInstallment = true,
            IssueDate = today,
            StartDate = today,
            EndDate = today.AddYears(1),
            NetPremium = amounts.Sum(),
            DownPayment = 0,
            InstallmentCount = amounts.Count,
        };
        seedContext.Policies.Add(policy);
        await seedContext.SaveChangesAsync();

        var installments = amounts
            .Select((amount, index) => new Installment
            {
                AgencyId = agencyId,
                PolicyId = policy.Id,
                SeqNo = index + 1,
                DueDate = today.AddMonths(monthsFromToday + index),
                SettlementDeadline = today.AddMonths(monthsFromToday + index).AddDays(3),
                Amount = amount,
                Status = InstallmentStatus.Unpaid,
            })
            .ToList();
        seedContext.Installments.AddRange(installments);
        await seedContext.SaveChangesAsync();

        return (policy, installments, resolvedCustomerId);
    }
}

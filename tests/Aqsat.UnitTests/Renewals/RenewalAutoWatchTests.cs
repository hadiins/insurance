using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Renewals;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Renewals;

/// <summary>
/// The renewal list must be derived from the agency's own policies, not from a nightly job having
/// run. The production symptom this pins: only hand-entered prospects appeared on «سررسید تمدید»,
/// because the job's window was <c>EndDate &gt;= today</c> — any policy that slipped past its end
/// date while the app pool was idle was excluded forever.
/// </summary>
[Collection(TestCollections.Base)]
public class RenewalAutoWatchTests
{
    [Fact]
    public async Task An_already_expired_policy_within_the_lookback_gets_watched_and_a_long_expired_one_does_not()
    {
        await using var context = TestDbContextFactory.Create();
        var fixture = await DevSeeder.SeedAuthFixtureAsync(context);
        await InsuranceLineSeeder.EnsureSeededAsync(context);
        AgencyContext.Current = fixture.AgencyAId;

        var thirdPartyLineId = await context.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var today = new DateOnly(2026, 3, 10);
        var customer = new Customer
        {
            AgencyId = fixture.AgencyAId,
            ExternalCode = $"EXT-{Guid.NewGuid():N}"[..12],
            FullName = "مشتری تمدید گذشته",
            Mobile = "09125556666",
        };
        var vehicle = new Vehicle { AgencyId = fixture.AgencyAId, Plate = "۱۲ب۱۲۲" };
        context.Customers.Add(customer);
        context.Vehicles.Add(vehicle);
        await context.SaveChangesAsync();

        Policy MakePolicy(string prefix, DateOnly endDate) => new()
        {
            AgencyId = fixture.AgencyAId,
            PolicyNumber = $"{prefix}-{Guid.NewGuid():N}"[..16],
            InsuranceLineId = thirdPartyLineId,
            CustomerId = customer.Id,
            VehicleId = vehicle.Id,
            ContractName = "تجارت آفرینان تسنیم",
            IsInstallment = false,
            IssueDate = today.AddYears(-1),
            StartDate = today.AddYears(-1),
            EndDate = endDate,
            NetPremium = 4_000_000m,
            Status = PolicyStatus.Active,
        };

        // Expired 30 days ago — still a renewal the agency can win.
        var recentlyExpired = MakePolicy("POL-RW-R", today.AddDays(-30));
        // Expired well beyond the lookback — historical, must not flood the list.
        var longExpired = MakePolicy("POL-RW-O", today.AddDays(-(RenewalAutoWatch.ExpiredLookbackDays + 30)));
        context.Policies.AddRange(recentlyExpired, longExpired);
        await context.SaveChangesAsync();

        var created = await RenewalAutoWatch.EnsureAsync(context, fixture.AgencyAId, today);

        Assert.Equal(1, created);
        var watches = await context.RenewalWatches.AsNoTracking().ToListAsync();
        var watch = Assert.Single(watches);
        Assert.Equal(recentlyExpired.EndDate, watch.CurrentExpiryDate);
        Assert.Equal(RenewalWatchStatus.Watching, watch.Status);
        Assert.Equal(customer.Id, watch.CustomerId);
        Assert.Equal(vehicle.AgencyId, watch.AgencyId);

        // Idempotent: a second page load (or the job running right after) creates nothing new.
        Assert.Equal(0, await RenewalAutoWatch.EnsureAsync(context, fixture.AgencyAId, today));
        Assert.Single(await context.RenewalWatches.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task A_policy_inside_the_configured_lead_window_is_watched_exactly_once()
    {
        await using var context = TestDbContextFactory.Create();
        var fixture = await DevSeeder.SeedAuthFixtureAsync(context);
        await InsuranceLineSeeder.EnsureSeededAsync(context);
        AgencyContext.Current = fixture.AgencyAId;

        var thirdPartyLineId = await context.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();

        var today = new DateOnly(2026, 3, 10);
        var customer = new Customer
        {
            AgencyId = fixture.AgencyAId,
            ExternalCode = $"EXT-{Guid.NewGuid():N}"[..12],
            FullName = "مشتری تمدید پیش‌رو",
            Mobile = "09127778888",
        };
        var vehicle = new Vehicle { AgencyId = fixture.AgencyAId, Plate = "۵۴د۵۴۴" };
        context.Customers.Add(customer);
        context.Vehicles.Add(vehicle);
        await context.SaveChangesAsync();

        var policy = new Policy
        {
            AgencyId = fixture.AgencyAId,
            PolicyNumber = $"POL-RW-N{Guid.NewGuid():N}"[..16],
            InsuranceLineId = thirdPartyLineId,
            CustomerId = customer.Id,
            VehicleId = vehicle.Id,
            ContractName = "تجارت آفرینان تسنیم",
            IsInstallment = false,
            IssueDate = today.AddYears(-1),
            StartDate = today.AddYears(-1),
            EndDate = today.AddDays(30),
            NetPremium = 4_000_000m,
            Status = PolicyStatus.Active,
        };
        context.Policies.Add(policy);
        await context.SaveChangesAsync();

        Assert.Equal(1, await RenewalAutoWatch.EnsureAsync(context, fixture.AgencyAId, today));
        Assert.Equal(0, await RenewalAutoWatch.EnsureAsync(context, fixture.AgencyAId, today.AddDays(1)));
        Assert.Single(await context.RenewalWatches.AsNoTracking().ToListAsync());
    }
}

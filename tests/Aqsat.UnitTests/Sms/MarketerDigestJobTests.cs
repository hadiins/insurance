using Aqsat.Application.Sms;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Jobs;
using Aqsat.Infrastructure.Payments;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Portal;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aqsat.UnitTests.Sms;

[Collection(TestCollections.Base)]
public class MarketerDigestJobTests
{
    private const string MarketerMobile = "09129998877";

    [Fact]
    public async Task Digest_goes_once_per_interval_with_overdue_count_and_payable_commission()
    {
        var today = new DateOnly(2026, 4, 10);
        await using var context = TestDbContextFactory.Create();
        var agencyId = await SeedAsync(context, today, intervalDays: 7);

        var sender = new RecordingSmsSender();
        var time = new MutableTimeProvider(new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero));
        var job = CreateJob(sender, time);

        await job.RunAsync();
        var digests = sender.Sent.Where(s => s.Mobile == MarketerMobile).ToList();
        Assert.Single(digests);
        Assert.Contains(Aqsat.Application.Common.PersianText.ToPersianDigits("1"), digests[0].Text);
        Assert.Contains(Aqsat.Application.Common.PersianText.ToPersianDigits(50_000m.ToString("N0")), digests[0].Text);

        sender.Sent.Clear();
        await job.RunAsync();
        time.Advance(TimeSpan.FromDays(3));
        await job.RunAsync();
        Assert.DoesNotContain(sender.Sent, s => s.Mobile == MarketerMobile);

        time.Advance(TimeSpan.FromDays(4));
        await job.RunAsync();
        Assert.Single(sender.Sent, s => s.Mobile == MarketerMobile);

        AgencyContext.Current = agencyId;
        Assert.Equal(2, await context.ReminderLogs.AsNoTracking().CountAsync(r => r.MarketerId != null));
    }

    [Fact]
    public async Task Digest_is_off_by_default()
    {
        var today = new DateOnly(2026, 4, 10);
        await using var context = TestDbContextFactory.Create();
        await SeedAsync(context, today, intervalDays: 0);

        var sender = new RecordingSmsSender();
        var job = CreateJob(sender, new MutableTimeProvider(new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)));
        await job.RunAsync();

        Assert.DoesNotContain(sender.Sent, s => s.Mobile == MarketerMobile);
    }

    private static async Task<Guid> SeedAsync(AppDbContext context, DateOnly today, int intervalDays)
    {
        var fixture = await DevSeeder.SeedAuthFixtureAsync(context);
        await InsuranceLineSeeder.EnsureSeededAsync(context);
        AgencyContext.Current = fixture.AgencyAId;
        var agencyId = fixture.AgencyAId;

        context.OrgSettings.Add(new OrgSettings { OrganizationId = agencyId, MarketerDigestIntervalDays = intervalDays });
        var lineId = await context.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode).Select(l => l.Id).FirstAsync();
        var marketer = new Marketer { AgencyId = agencyId, FullName = "بازاریاب آزمون", Mobile = MarketerMobile, Type = MarketerType.Independent };
        var customer = new Customer { AgencyId = agencyId, ExternalCode = $"EXT-{Guid.NewGuid():N}"[..12], FullName = "مشتری بازاریاب", Mobile = "09121110000" };
        var vehicle = new Vehicle { AgencyId = agencyId, Plate = "11ب111" };
        context.AddRange(marketer, customer, vehicle);
        await context.SaveChangesAsync();

        var policy = new Policy
        {
            AgencyId = agencyId,
            PolicyNumber = $"POL-MKT-{Guid.NewGuid():N}"[..16],
            InsuranceLineId = lineId,
            CustomerId = customer.Id,
            VehicleId = vehicle.Id,
            ContractName = "تجارت آفرینان تسنیم",
            IsInstallment = true,
            IssueDate = today.AddMonths(-1),
            StartDate = today.AddMonths(-1),
            EndDate = today.AddMonths(11),
            NetPremium = 2_000_000m,
            DownPayment = 0,
            InstallmentCount = 2,
            MarketerId = marketer.Id,
            MarketerRatePercent = 5m,
        };
        context.Policies.Add(policy);
        await context.SaveChangesAsync();

        var overdue = new Installment
        {
            AgencyId = agencyId, PolicyId = policy.Id, SeqNo = 1,
            DueDate = today.AddDays(-2), SettlementDeadline = today.AddDays(1),
            Amount = 1_000_000m, Status = InstallmentStatus.Unpaid,
        };
        var settled = new Installment
        {
            AgencyId = agencyId, PolicyId = policy.Id, SeqNo = 2,
            DueDate = today.AddDays(-1), SettlementDeadline = today.AddDays(2),
            Amount = 1_000_000m, PaidAmount = 1_000_000m, Status = InstallmentStatus.Settled,
        };
        context.Installments.AddRange(overdue, settled);
        await context.SaveChangesAsync();

        context.CommissionEntries.Add(new CommissionEntry
        {
            AgencyId = agencyId, MarketerId = marketer.Id, PolicyId = policy.Id, InstallmentId = settled.Id,
            BasePortion = 1_000_000m, RatePercent = 5m, Amount = 50_000m,
            Status = CommissionStatus.Payable, EligibleAt = DateTimeOffset.UtcNow,
        });
        await context.SaveChangesAsync();
        return agencyId;
    }

    private static SmsReminderJob CreateJob(ISmsSender sender, TimeProvider timeProvider)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Portal:PublicBaseUrl"] = "https://portal.example.com",
            ["Sms:ReminderMaxParallelAgencies"] = "1",
        }).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton(sender);
        services.AddScoped(_ => TestDbContextFactory.Create());
        services.AddScoped(sp => new GatewayPaymentCoordinator(
            sp.GetRequiredService<AppDbContext>(),
            [new MockPaymentGateway(NullLogger<MockPaymentGateway>.Instance)],
            config));
        services.AddScoped(sp => new InstallmentPaymentLinkService(
            sp.GetRequiredService<AppDbContext>(),
            sp.GetRequiredService<GatewayPaymentCoordinator>(),
            config));

        var provider = services.BuildServiceProvider();
        return new SmsReminderJob(
            provider.GetRequiredService<IServiceScopeFactory>(), timeProvider, config, NullLogger<SmsReminderJob>.Instance);
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class RecordingSmsSender : ISmsSender
    {
        public List<(string Mobile, string Text)> Sent { get; } = [];

        public Task<bool> SendAsync(string mobile, string text, Guid agencyId, CancellationToken ct = default)
        {
            Sent.Add((mobile, text));
            return Task.FromResult(true);
        }
    }
}

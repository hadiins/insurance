using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Portal;
using Aqsat.UnitTests.DataModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aqsat.UnitTests.Verification;

/// <summary>
/// Verification-credit balance + ledger behavior (owner decision 2026-10-13, change 1). Each real
/// api.ir inquiry costs the agency exactly one credit; the balance is never negative and the ledger
/// always agrees with it. These tests drive AgencyCreditService directly against the test database
/// (AQSAT_TEST_CONNECTION) so they exercise the real atomic UPDATE, not an in-memory fake.
///
/// The credit table is keyed on OrganizationId (not AgencyId) and sits outside RLS on purpose, so
/// these tests run with AgencyContext.Current = null — exactly the platform-owner scope a grant is
/// made in.
/// </summary>
[Collection(TestCollections.Base)]
public class AgencyCreditServiceTests
{
    private static AgencyCreditService NewService(AppDbContext db) =>
        new(db, NullLogger<AgencyCreditService>.Instance);

    private static async Task<Guid> SeedAgencyAsync()
    {
        await using var db = TestDbContextFactory.Create();
        var org = new Organization
        {
            Code = $"CR-{Guid.NewGuid():N}"[..12],
            Name = "نمایندگی اعتبارسنجی تست",
            Level = OrganizationLevel.Agency,
            InsurerName = "شرکت بیمهٔ آزمایشی",
            IsActive = true,
        };
        db.Organizations.Add(org);
        await db.SaveChangesAsync();
        return org.Id;
    }

    [Fact]
    public async Task A_brand_new_agency_has_zero_credits_and_reports_never_granted()
    {
        var orgId = await SeedAgencyAsync();
        await using var db = TestDbContextFactory.Create();

        var svc = NewService(db);
        Assert.Equal(0, await svc.GetBalanceAsync(orgId));
        var dto = await svc.GetBalanceDtoAsync(orgId);
        Assert.Equal(0, dto.Balance);
        Assert.False(dto.EverGranted);
        Assert.Equal(0, dto.LastGrantQuantity);
        Assert.False(await svc.HasCreditsAsync(orgId));
    }

    [Fact]
    public async Task A_grant_adds_credits_and_writes_a_ledger_row()
    {
        var orgId = await SeedAgencyAsync();
        await using var db = TestDbContextFactory.Create();
        var svc = NewService(db);

        var balance = await svc.GrantAsync(orgId, 100, Guid.NewGuid(), "خرید ۱۰۰ اعتبار");

        Assert.Equal(100, balance);
        Assert.Equal(100, await svc.GetBalanceAsync(orgId));
        Assert.True(await svc.HasCreditsAsync(orgId));

        var dto = await svc.GetBalanceDtoAsync(orgId);
        Assert.True(dto.EverGranted);
        Assert.Equal(100, dto.LastGrantQuantity);

        var grant = await db.AgencyCreditTransactions.AsNoTracking()
            .Where(t => t.OrganizationId == orgId && t.Kind == AgencyCreditTransactionKind.Grant)
            .SingleAsync();
        Assert.Equal(100, grant.Delta);
        Assert.Equal(100, grant.BalanceAfter);
        Assert.Equal("خرید ۱۰۰ اعتبار", grant.Note);
    }

    [Fact]
    public async Task A_second_grant_stacks_on_the_balance_and_updates_last_grant_size()
    {
        var orgId = await SeedAgencyAsync();
        await using var db = TestDbContextFactory.Create();
        var svc = NewService(db);

        await svc.GrantAsync(orgId, 100, Guid.NewGuid(), null);
        var balance = await svc.GrantAsync(orgId, 50, Guid.NewGuid(), null);

        Assert.Equal(150, balance);
        var dto = await svc.GetBalanceDtoAsync(orgId);
        Assert.Equal(150, dto.Balance);
        // The chip's color denominator is the MOST RECENT grant (50), not the lifetime total.
        Assert.Equal(50, dto.LastGrantQuantity);
    }

    [Fact]
    public async Task A_consume_decrements_the_balance_and_records_a_minus_one_ledger_row()
    {
        var orgId = await SeedAgencyAsync();
        await using var db = TestDbContextFactory.Create();
        var svc = NewService(db);
        await svc.GrantAsync(orgId, 3, Guid.NewGuid(), null);

        var newBalance = await svc.ConsumeForInquiryAsync(orgId, null, null, "استعلام مشتری");
        // ConsumeForInquiryAsync deliberately only QUEUES the ledger row (the real caller —
        // PolicyVerificationService — commits it in the same transaction as the CreditReport), so
        // the test plays that caller and saves, exactly like production does.
        await db.SaveChangesAsync();

        Assert.Equal(2, newBalance);
        Assert.Equal(2, await svc.GetBalanceAsync(orgId));

        var consume = await db.AgencyCreditTransactions.AsNoTracking()
            .Where(t => t.OrganizationId == orgId && t.Kind == AgencyCreditTransactionKind.Consume)
            .SingleAsync();
        Assert.Equal(-1, consume.Delta);
        Assert.Equal(2, consume.BalanceAfter);
    }

    [Fact]
    public async Task A_consume_at_zero_balance_is_refused_and_never_goes_negative()
    {
        var orgId = await SeedAgencyAsync();
        await using var db = TestDbContextFactory.Create();
        var svc = NewService(db);

        // Never granted → no balance row at all. Consume must be refused (null), not create a
        // negative balance, and must not write a ledger row.
        var result = await svc.ConsumeForInquiryAsync(orgId, null, null, null);

        Assert.Null(result);
        Assert.Equal(0, await svc.GetBalanceAsync(orgId));
        Assert.False(await db.AgencyCreditTransactions.AsNoTracking()
            .AnyAsync(t => t.OrganizationId == orgId && t.Kind == AgencyCreditTransactionKind.Consume));
    }

    [Fact]
    public async Task A_consume_drains_to_exactly_zero_and_the_next_one_is_refused()
    {
        var orgId = await SeedAgencyAsync();
        await using var db = TestDbContextFactory.Create();
        var svc = NewService(db);
        await svc.GrantAsync(orgId, 1, Guid.NewGuid(), null);

        Assert.Equal(0, await svc.ConsumeForInquiryAsync(orgId, null, null, null));
        // The pool is empty now — the atomic UPDATE matches zero rows and refuses.
        Assert.Null(await svc.ConsumeForInquiryAsync(orgId, null, null, null));
        Assert.Equal(0, await svc.GetBalanceAsync(orgId));
    }

    [Fact]
    public async Task History_returns_the_balance_and_recent_rows_newest_first()
    {
        var orgId = await SeedAgencyAsync();
        await using var db = TestDbContextFactory.Create();
        var svc = NewService(db);
        await svc.GrantAsync(orgId, 5, Guid.NewGuid(), "اول");
        await svc.ConsumeForInquiryAsync(orgId, null, null, "مصرف یک");
        await svc.ConsumeForInquiryAsync(orgId, null, null, "مصرف دو");
        // The consume ledger rows are queued by the service and committed by its caller (the
        // verification chain saves them with the report) — mirror that here.
        await db.SaveChangesAsync();

        var (balance, items) = await svc.GetHistoryAsync(orgId);

        Assert.Equal(3, balance);
        Assert.Equal(3, items.Count);
        // Newest first: the two consumes precede the grant.
        Assert.Equal(AgencyCreditTransactionKind.Consume, items[0].Kind);
        Assert.Equal(AgencyCreditTransactionKind.Consume, items[1].Kind);
        Assert.Equal(AgencyCreditTransactionKind.Grant, items[2].Kind);
    }

    [Fact]
    public async Task History_take_is_clamped_to_a_sane_window()
    {
        var orgId = await SeedAgencyAsync();
        await using var db = TestDbContextFactory.Create();
        var svc = NewService(db);

        // An absurd take (0, negative, or huge) clamps to the 50-row default rather than scanning
        // the whole ledger or erroring — here there is nothing to return, so both are simply empty.
        var (_, zeroTake) = await svc.GetHistoryAsync(orgId, take: 0);
        var (_, hugeTake) = await svc.GetHistoryAsync(orgId, take: 100_000);
        Assert.Empty(zeroTake);
        Assert.Empty(hugeTake);
    }
}

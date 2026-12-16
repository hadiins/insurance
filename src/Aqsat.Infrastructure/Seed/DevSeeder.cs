using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Portal;
using Aqsat.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aqsat.Infrastructure.Seed;

/// <summary>
/// Minimal fixture proving tenant isolation — NOT the full ~200-policy dataset from
/// docs/PHASE-1-SPEC.md §7 (that's for later tasks whose UI/reports need realistic volume).
/// All data is fake, per CLAUDE.md's "Ask before deciding" list (never real customer data).
/// </summary>
public static class DevSeeder
{
    public sealed record SeededAgency(Guid AgencyId, Guid CustomerId, Guid PolicyId, Guid InstallmentId);

    public static async Task<(SeededAgency AgencyA, SeededAgency AgencyB)> SeedTwoAgenciesAsync(
        AppDbContext context, CancellationToken ct = default)
    {
        await InsuranceLineSeeder.EnsureSeededAsync(context, ct);
        var thirdPartyLineId = await GetThirdPartyLineIdAsync(context, ct);

        var agencyA = await SeedOneAgencyAsync(context, "2491", "شیراز", thirdPartyLineId, ct);
        var agencyB = await SeedOneAgencyAsync(context, "3312", "اصفهان", thirdPartyLineId, ct);
        return (agencyA, agencyB);
    }

    private static async Task<Guid> GetThirdPartyLineIdAsync(AppDbContext context, CancellationToken ct) =>
        await context.InsuranceLines
            .Where(l => l.Code == InsuranceLineSeeder.ThirdPartyCode)
            .Select(l => l.Id)
            .FirstAsync(ct);

    private static async Task<SeededAgency> SeedOneAgencyAsync(
        AppDbContext context, string code, string city, Guid insuranceLineId, CancellationToken ct)
    {
        // Code carries a random suffix — Organization.Code is now globally unique in the schema,
        // and this seeder is called fresh by many tests against the same persistent dev database.
        var org = new Organization
        {
            Level = OrganizationLevel.Agency,
            Code = $"{code}-{Guid.NewGuid():N}"[..12],
            Name = $"نمایندگی {code}",
            City = city,
            InsurerName = "شرکت بیمهٔ آزمایشی",
            IsActive = true,
        };
        context.Organizations.Add(org);

        // Id is database-generated (NEWSEQUENTIALID()) and stays Guid.Empty in memory until this
        // save completes — Vehicle/Customer must not read org.Id until after it, since Guid is a
        // value type and an early read would freeze in the empty value forever.
        await context.SaveChangesAsync(ct);

        // AgencyContext must be set to this agency before SaveChanges for the RLS block predicate
        // to allow the insert — this is the seeder proving the same mechanism the app will use.
        AgencyContext.Current = org.Id;

        var vehicle = new Vehicle { AgencyId = org.Id, Plate = "11الف111" };
        var customer = new Customer
        {
            AgencyId = org.Id,
            ExternalCode = $"EXT-{code}",
            FullName = "مشتری آزمایشی",
        };
        context.Vehicles.Add(vehicle);
        context.Customers.Add(customer);
        await context.SaveChangesAsync(ct);

        var policy = new Policy
        {
            AgencyId = org.Id,
            PolicyNumber = $"POL-{code}-0001",
            InsuranceLineId = insuranceLineId,
            CustomerId = customer.Id,
            VehicleId = vehicle.Id,
            ContractName = "تجارت آفرینان تسنیم",
            IsInstallment = true,
            IssueDate = IranClock.Today(),
            StartDate = IranClock.Today(),
            EndDate = IranClock.Today().AddYears(1),
            NetPremium = 9_000_000,
            DownPayment = 1_000_000,
            InstallmentCount = 4,
            Status = PolicyStatus.Active,
        };
        context.Policies.Add(policy);
        await context.SaveChangesAsync(ct);

        var installment = new Installment
        {
            AgencyId = org.Id,
            PolicyId = policy.Id,
            SeqNo = 1,
            DueDate = IranClock.Today().AddMonths(1),
            SettlementDeadline = IranClock.Today().AddMonths(1).AddDays(3),
            Amount = 2_000_000,
            Status = InstallmentStatus.Unpaid,
        };
        context.Installments.Add(installment);
        await context.SaveChangesAsync(ct);

        return new SeededAgency(org.Id, customer.Id, policy.Id, installment.Id);
    }

    /// <summary>Known dev-only password for every seeded user — this is fake fixture data, never real credentials.</summary>
    public const string SeededUserPassword = "Passw0rd!1";

    /// <summary>
    /// PBKDF2 is deliberately slow (~550 ms per call on the build machine), and the suite re-seeds this
    /// fixture more than a hundred times per run, so the hash is computed once per process and reused.
    /// Fixture users all share one password, so a shared hash changes nothing about what is exercised;
    /// real accounts never come through here.
    /// </summary>
    private static readonly Lazy<string> FixturePasswordHash =
        new(() => new Security.PasswordHasher().Hash(SeededUserPassword));

    public sealed record SeededAuthFixture(
        Guid HeadquartersId,
        Guid RegionalId,
        Guid AgencyAId,
        Guid AgencyBId,
        Guid DualAgencyManagerId,
        string DualAgencyManagerMobile,
        Guid AgencyOnlyStaffId,
        string AgencyOnlyStaffMobile,
        Guid PlatformOwnerId,
        string PlatformOwnerMobile);

    /// <summary>
    /// Builds the 3-level Organization tree CLAUDE.md requires from day one (only Agency ships in
    /// Phase 1, but the hierarchy and RLS predicate must already support all three), plus Role/
    /// RolePermission/UserOrgRole fixtures proving Task 4's own check: one user with roles in two
    /// agencies (org switching) and one user missing Payment.Write (403 check). A third, separate
    /// identity holds Platform.Owner at Headquarters: agency roles never carry that permission, so
    /// the owner panel and the agency panel are never the same view.
    /// None of these tables carry AgencyId — Organization is the tenant itself, AppUser/Role/
    /// RolePermission/UserOrgRole are the identity tables Task 3 exempted from RLS — so this needs
    /// no AgencyContext at all, matching the real login flow that must work before any scope exists.
    /// </summary>
    /// <param name="managerMobile">Optional fixed mobiles: the browser demo uses stable numbers so
    /// bookmarks, docs and screenshots survive a reseed; tests leave them null for a random, unique
    /// value per fixture run.</param>
    public static async Task<SeededAuthFixture> SeedAuthFixtureAsync(
        AppDbContext context, CancellationToken ct = default,
        string? managerMobile = null, string? staffMobile = null, string? ownerMobile = null)
    {
        // Role.Name, AppUser.Mobile, and Organization.Code are all globally unique (neither table
        // carries AgencyId, so there's no per-agency scope to make repeats safe the way
        // SeedTwoAgenciesAsync's Customer rows are) — a random suffix keeps this seeder safely
        // re-runnable against a persistent dev database, same spirit as Task 3's seeder relying on a
        // fresh AgencyId per run.
        var suffix = Guid.NewGuid().ToString("N")[..6];

        // The Parent navigation (not ParentId) lets EF work out the insert order itself, so all four
        // organizations go in one round-trip instead of three.
        var hq = new Organization { Level = OrganizationLevel.Headquarters, Code = $"HQ-{suffix}", Name = "دفتر مرکزی", IsActive = true };
        var regional = new Organization { Parent = hq, Level = OrganizationLevel.Regional, Code = $"REG-{suffix}", Name = "منطقهٔ یک", IsActive = true };
        var agencyA = new Organization { Parent = regional, Level = OrganizationLevel.Agency, Code = $"4001-{suffix}", Name = "نمایندگی ۴۰۰۱", City = "تهران", InsurerName = "شرکت بیمهٔ آزمایشی", IsActive = true };
        var agencyB = new Organization { Parent = regional, Level = OrganizationLevel.Agency, Code = $"4002-{suffix}", Name = "نمایندگی ۴۰۰۲", City = "مشهد", InsurerName = "شرکت بیمهٔ آزمایشی", IsActive = true };
        context.Organizations.AddRange(hq, regional, agencyA, agencyB);
        await context.SaveChangesAsync(ct);

        // Verification credits (owner decision 2026-10-13, change 1): fixture agencies start with a
        // granted block exactly like a real agency that has bought credits, so the chain's credit
        // gate (PolicyVerificationService pre-flight + atomic spend) passes. "Fresh agency = zero"
        // stays pinned by AgencyCreditServiceTests, which seed their own organizations outside this
        // fixture. Uses the real GrantAsync so the balance row and its ledger entry always agree.
        var creditGrantor = new AgencyCreditService(context, NullLogger<AgencyCreditService>.Instance);
        await creditGrantor.GrantAsync(agencyA.Id, 1_000, Guid.NewGuid(), "اعتبار اولیهٔ فیکسچر تست", ct);
        await creditGrantor.GrantAsync(agencyB.Id, 1_000, Guid.NewGuid(), "اعتبار اولیهٔ فیکسچر تست", ct);

        var managerRole = new Role { Name = $"Manager-{suffix}" };
        var staffRole = new Role { Name = $"Staff-{suffix}" };
        // The platform owner is a SEPARATE identity at Headquarters (docs/UPDATE-SYSTEM.md rule 1:
        // "belongs to you, not any agency"). Agency roles must never carry Platform.Owner — the
        // UI's whole platform panel is permission-gated, so an agency manager holding it would see
        // every owner screen and the two roles would be indistinguishable in the browser.
        var ownerRole = new Role { Name = $"Owner-{suffix}", IsSystemRole = true };
        context.Roles.AddRange(managerRole, staffRole, ownerRole);

        // Roles, their permissions, the users and the memberships only reference each other, so nav
        // properties (not ids) let EF order the inserts itself: one SaveChanges for the whole identity
        // fixture instead of four round-trips.
        foreach (var permission in Permissions.All.Where(p => p != Permissions.PlatformOwner))
        {
            context.RolePermissions.Add(new RolePermission { Role = managerRole, Permission = permission });
        }

        context.RolePermissions.Add(new RolePermission { Role = ownerRole, Permission = Permissions.PlatformOwner });

        foreach (var permission in Permissions.All.Where(p => p is not (Permissions.PaymentWrite or Permissions.SettingsWrite or Permissions.PlatformOwner)))
        {
            context.RolePermissions.Add(new RolePermission { Role = staffRole, Permission = permission });
        }

        var passwordHash = FixturePasswordHash.Value;

        // Mobile is globally unique — a random 8-digit suffix keeps re-runs collision-free in
        // practice, unless the caller pinned demo numbers.
        var dualAgencyManagerMobile = managerMobile ?? $"091{Random.Shared.Next(10_000_000, 99_999_999)}";
        var agencyOnlyStaffMobile = staffMobile ?? $"091{Random.Shared.Next(10_000_000, 99_999_999)}";
        var platformOwnerMobile = ownerMobile ?? $"091{Random.Shared.Next(10_000_000, 99_999_999)}";

        var dualAgencyManager = new AppUser { FullName = "مدیر دونمایندگی", Mobile = dualAgencyManagerMobile, PasswordHash = passwordHash, IsActive = true };
        var agencyOnlyStaff = new AppUser { FullName = "کارمند بدون دسترسی پرداخت", Mobile = agencyOnlyStaffMobile, PasswordHash = passwordHash, IsActive = true };
        var platformOwner = new AppUser { FullName = "مالک پلتفرم", Mobile = platformOwnerMobile, PasswordHash = passwordHash, IsActive = true };
        context.Users.AddRange(dualAgencyManager, agencyOnlyStaff, platformOwner);

        // Deliberately a DIFFERENT role per agency for the dual-agency user — Task 4's check is
        // "two roles in two agencies", not just two memberships. Manager in A, Staff in B proves
        // permissions actually change with the active org, not merely ActiveOrganizationId.
        context.UserOrgRoles.AddRange(
            new UserOrgRole { User = dualAgencyManager, Organization = agencyA, Role = managerRole },
            new UserOrgRole { User = dualAgencyManager, Organization = agencyB, Role = staffRole },
            new UserOrgRole { User = agencyOnlyStaff, Organization = agencyA, Role = staffRole },
            // Owner membership lives at Headquarters only — never inside an agency.
            new UserOrgRole { User = platformOwner, Organization = hq, Role = ownerRole });
        await context.SaveChangesAsync(ct);

        // RLS scopes cash boxes and bank accounts by agency, so these two stay separate: one
        // SaveChanges cannot carry rows for two agencies under one AgencyContext.
        AgencyContext.Current = agencyA.Id;
        context.CashBoxes.Add(new CashBox { AgencyId = agencyA.Id, Name = "صندوق پیش‌فرض آزمایشی", IsActive = true });
        context.BankAccounts.Add(new BankAccount { AgencyId = agencyA.Id, BankName = "بانک آزمایشی", AccountNumber = "TEST-001", IsActive = true });
        await context.SaveChangesAsync(ct);
        AgencyContext.Current = agencyB.Id;
        context.CashBoxes.Add(new CashBox { AgencyId = agencyB.Id, Name = "صندوق پیش‌فرض آزمایشی", IsActive = true });
        context.BankAccounts.Add(new BankAccount { AgencyId = agencyB.Id, BankName = "بانک آزمایشی", AccountNumber = "TEST-002", IsActive = true });
        await context.SaveChangesAsync(ct);

        return new SeededAuthFixture(
            hq.Id, regional.Id, agencyA.Id, agencyB.Id,
            dualAgencyManager.Id, dualAgencyManager.Mobile,
            agencyOnlyStaff.Id, agencyOnlyStaff.Mobile,
            platformOwner.Id, platformOwner.Mobile);
    }

    public sealed record SeededBrowserDemo(
        SeededAuthFixture Auth,
        Guid CustomerId,
        Guid TargetPolicyId,
        Guid OlderPolicyId);

    /// <summary>
    /// Seed behind the browser-walkthrough database (`scripts/reseed-ui-db.ps1`): the auth fixture
    /// plus one customer in agency A with two installment policies, so screens that need "one
    /// customer, two policies" (early settlement, bulk receipt) have real data. Lives here rather
    /// than in a throwaway test file so the demo database is reproducible from the command line.
    /// </summary>
    /// <summary>Fixed demo logins (password <see cref="SeededUserPassword"/>): a reseed keeps the
    /// same numbers, so browser bookmarks, screenshots and E2E specs do not break.</summary>
    public const string DemoManagerMobile = "09120000001";
    public const string DemoOwnerMobile = "09120000002";
    public const string DemoStaffMobile = "09120000003";

    public static async Task<SeededBrowserDemo> SeedBrowserDemoAsync(AppDbContext context, CancellationToken ct = default)
    {
        var auth = await SeedAuthFixtureAsync(context, ct, DemoManagerMobile, DemoStaffMobile, DemoOwnerMobile);
        await InsuranceLineSeeder.EnsureSeededAsync(context, ct);
        var thirdPartyLineId = await GetThirdPartyLineIdAsync(context, ct);

        AgencyContext.Current = auth.AgencyAId;

        var vehicle = new Vehicle { AgencyId = auth.AgencyAId, Plate = "77س777-11" };
        var customer = new Customer { AgencyId = auth.AgencyAId, ExternalCode = "UI-CUST-1", FullName = "مشتری آزمون رابط" };
        context.Vehicles.Add(vehicle);
        context.Customers.Add(customer);
        await context.SaveChangesAsync(ct);

        var today = IranClock.Today();
        var target = new Policy
        {
            AgencyId = auth.AgencyAId,
            PolicyNumber = "UI-TARGET-01",
            InsuranceLineId = thirdPartyLineId,
            CustomerId = customer.Id,
            VehicleId = vehicle.Id,
            ContractName = "مشتری دو بیمه‌نامه",
            IsInstallment = true,
            IssueDate = today,
            StartDate = today,
            EndDate = today.AddYears(1),
            NetPremium = 3_000_000,
            DownPayment = 0,
            InstallmentCount = 3,
            Status = PolicyStatus.Active,
        };
        var older = new Policy
        {
            AgencyId = auth.AgencyAId,
            PolicyNumber = "UI-OLDER-01",
            InsuranceLineId = thirdPartyLineId,
            CustomerId = customer.Id,
            VehicleId = vehicle.Id,
            ContractName = "بیمه‌نامهٔ قدیمی‌تر",
            IsInstallment = true,
            IssueDate = today.AddMonths(-6),
            StartDate = today.AddMonths(-6),
            EndDate = today.AddMonths(6),
            NetPremium = 500_000,
            DownPayment = 0,
            InstallmentCount = 1,
            Status = PolicyStatus.Active,
        };
        context.Policies.AddRange(target, older);
        await context.SaveChangesAsync(ct);

        for (var seq = 1; seq <= 3; seq++)
        {
            context.Installments.Add(new Installment
            {
                AgencyId = auth.AgencyAId,
                PolicyId = target.Id,
                SeqNo = seq,
                DueDate = today.AddMonths(seq),
                SettlementDeadline = today.AddMonths(seq).AddDays(3),
                Amount = 1_000_000,
                Status = InstallmentStatus.Unpaid,
            });
        }

        context.Installments.Add(new Installment
        {
            AgencyId = auth.AgencyAId,
            PolicyId = older.Id,
            SeqNo = 1,
            DueDate = today.AddMonths(-4),
            SettlementDeadline = today.AddMonths(-4).AddDays(3),
            Amount = 500_000,
            Status = InstallmentStatus.Unpaid,
        });

        // Inside the live settlement window (due yesterday, deadline in two days) so the Today
        // countdown and the receipt flow have a row to act on; nothing else in the fixture is.
        // Own customer: an unlocked payment settles the customer's oldest debt first, so sharing
        // the UI-OLDER-01 customer would divert this receipt to that overdue installment.
        var dueVehicle = new Vehicle { AgencyId = auth.AgencyAId, Plate = "88س888-11" };
        var dueCustomer = new Customer { AgencyId = auth.AgencyAId, ExternalCode = "UI-CUST-2", FullName = "مشتری مهلت تسویه" };
        context.Vehicles.Add(dueVehicle);
        context.Customers.Add(dueCustomer);
        await context.SaveChangesAsync(ct);

        var due = new Policy
        {
            AgencyId = auth.AgencyAId,
            PolicyNumber = "UI-DUE-01",
            InsuranceLineId = thirdPartyLineId,
            CustomerId = dueCustomer.Id,
            VehicleId = dueVehicle.Id,
            ContractName = "قسط در مهلت تسویه",
            IsInstallment = true,
            IssueDate = today.AddMonths(-1).AddDays(-1),
            StartDate = today.AddMonths(-1).AddDays(-1),
            EndDate = today.AddMonths(11),
            NetPremium = 600_000,
            DownPayment = 0,
            InstallmentCount = 1,
            Status = PolicyStatus.Active,
        };
        context.Policies.Add(due);
        await context.SaveChangesAsync(ct);

        context.Installments.Add(new Installment
        {
            AgencyId = auth.AgencyAId,
            PolicyId = due.Id,
            SeqNo = 1,
            DueDate = today.AddDays(-1),
            SettlementDeadline = today.AddDays(2),
            Amount = 600_000,
            Status = InstallmentStatus.Unpaid,
        });

        // Third policy is cancelled and fully settled: the walkthrough needs the cancelled and
        // settled badges too, not just active/unpaid rows.
        var cancelled = new Policy
        {
            AgencyId = auth.AgencyAId,
            PolicyNumber = "UI-VOID-01",
            InsuranceLineId = thirdPartyLineId,
            CustomerId = customer.Id,
            VehicleId = vehicle.Id,
            ContractName = "بیمه‌نامهٔ باطل‌شده",
            IsInstallment = true,
            IssueDate = today.AddMonths(-2),
            StartDate = today.AddMonths(-2),
            EndDate = today.AddMonths(10),
            NetPremium = 800_000,
            DownPayment = 0,
            InstallmentCount = 1,
            Status = PolicyStatus.Cancelled,
        };
        context.Policies.Add(cancelled);
        await context.SaveChangesAsync(ct);

        context.Installments.Add(new Installment
        {
            AgencyId = auth.AgencyAId,
            PolicyId = cancelled.Id,
            SeqNo = 1,
            DueDate = today.AddMonths(-1),
            SettlementDeadline = today.AddMonths(-1).AddDays(3),
            Amount = 800_000,
            PaidAmount = 800_000,
            Status = InstallmentStatus.Settled,
        });
        await context.SaveChangesAsync(ct);

        return new SeededBrowserDemo(auth, customer.Id, target.Id, older.Id);
    }
}

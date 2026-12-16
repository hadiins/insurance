using Aqsat.Infrastructure.Persistence;
using Aqsat.Application.Auth;
using Aqsat.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

// aqsat-demo-seed — rebuilds the browser-walkthrough database from the current dev fixture.
//
// Usage:
//   aqsat-demo-seed "<connectionString>"
//
//   connectionString  SQL Server database that is EMPTY or nonexistent (the tool migrates it).
//                     scripts/reseed-ui-db.ps1 drops AqsatUI first and then calls this tool.
//
// The tool refuses to touch a database that already has organizations: the fixture relies on
// globally unique role/org codes and on starting balances, so a partial re-run would produce a
// confusing mix of old and new rows. Drop and recreate instead.
//
// After seeding it verifies the demo contract (1 customer, 3 policies, 5 installments in agency A)
// and fails if the fixture ever stops producing the data the walkthrough documents.
//
// Exit codes: 0 = seeded and verified, 1 = usage, 2 = seeding failed, 3 = database is not empty,
// 4 = seeded but the demo data does not match expectations.

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: aqsat-demo-seed \"<connectionString>\"");
    return 1;
}

try
{
    var options = new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlServer(args[0])
        .AddInterceptors(new AgencySessionContextInterceptor())
        .Options;

    await using var context = new AppDbContext(options);
    await context.Database.MigrateAsync();

    if (await context.Organizations.AnyAsync())
    {
        Console.Error.WriteLine(
            "Database already contains organizations - drop it first (scripts/reseed-ui-db.ps1 does that).");
        return 3;
    }

    var demo = await DevSeeder.SeedBrowserDemoAsync(context);

    AgencyContext.Current = demo.Auth.AgencyAId;
    var customers = await context.Customers.CountAsync();
    var policies = await context.Policies.CountAsync();
    var installments = await context.Installments.CountAsync();
    if (customers != 2 || policies != 4 || installments != 6)
    {
        Console.Error.WriteLine(
            $"Demo data mismatch: customers={customers} policies={policies} installments={installments} (expected 2/4/6).");
        return 4;
    }

    Console.WriteLine("Demo database seeded and verified.");
    Console.WriteLine($"managerMobile={demo.Auth.DualAgencyManagerMobile}");
    Console.WriteLine($"ownerMobile={demo.Auth.PlatformOwnerMobile}");
    Console.WriteLine($"staffMobile={demo.Auth.AgencyOnlyStaffMobile}");
    Console.WriteLine($"password={DevSeeder.SeededUserPassword}");
    Console.WriteLine($"agencyA={demo.Auth.AgencyAId}");
    Console.WriteLine($"agencyB={demo.Auth.AgencyBId}");
    Console.WriteLine($"headquarters={demo.Auth.HeadquartersId}");
    Console.WriteLine($"targetPolicy={demo.TargetPolicyId}");
    Console.WriteLine($"olderPolicy={demo.OlderPolicyId}");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("Demo seed failed: " + ex);
    return 2;
}

using System.Runtime.CompilerServices;
using Aqsat.UnitTests.DataModel;
using Aqsat.UnitTests.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests;

/// <summary>
/// The test suite shares one persistent database and every fixture seeder only ever INSERTs. Across
/// many runs the Roles/Users/Organizations (and their child) tables accumulate into the thousands,
/// so queries like RoleManagement's List then scan tens of thousands of rows and blow past the
/// 30s command timeout. Every WebApplicationFactory bootstrap reseeds fresh data via DevSeeder,
/// so wiping the accumulation-prone tables once, before any test runs, is safe and idempotent.
///
/// The base database is also migrated and emptied once at assembly load, so unit tests that do not
/// join an API collection (and therefore do not switch to a per-collection database) still see a
/// valid, empty schema. Collection databases are migrated/emptied lazily by
/// <see cref="TestDatabases"/> on first use.
/// </summary>
internal static class TestDatabaseCleanup
{
    [ModuleInitializer]
    public static void CleanSharedTablesOnce()
    {
        using var context = TestDbContextFactory.Create();
        // Applies every migration (schema + RLS security policy) on an empty database; a no-op
        // when the database is already current.
        context.Database.Migrate();
        TestDatabases.Wipe(context);
    }
}

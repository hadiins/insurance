using System.Runtime.CompilerServices;
using Aqsat.UnitTests.DataModel;
using Aqsat.UnitTests.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests;

/// <summary>
/// Every test database persists between runs and fixture seeders only ever INSERT, so
/// Roles/Users/Organizations and their children accumulate until queries like RoleManagement's
/// List scan tens of thousands of rows and blow past the 30s command timeout.
///
/// The base database is migrated and emptied once at assembly load so unit tests that stay outside
/// an API collection see a valid, empty schema; each collection database is wiped by
/// <see cref="TestDatabases.Use"/> from its fixture.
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

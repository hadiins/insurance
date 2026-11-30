using System.Collections.Concurrent;
using System.Reflection;
using Aqsat.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Xunit.Sdk;

namespace Aqsat.UnitTests.Testing;

/// <summary>
/// One SQL Server database per xUnit collection. AQSAT_TEST_CONNECTION still names the base
/// database (`AqsatTest` in CI, `AqsatE2E` locally); the N-th collection uses
/// `&lt;base&gt;_&lt;collection&gt;`, so a test can only ever see data its own collection created.
/// That removes the old shared-database contract ("do not rely on order") from day-to-day tests.
///
/// The switch is process-wide (the API host reads AQSAT_TEST_CONNECTION when it builds), which is
/// why the assembly disables test parallelization — see AssemblyInfo.cs.
/// </summary>
public static class TestDatabases
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> Prepared = new(StringComparer.OrdinalIgnoreCase);

    public static string BaseConnection { get; } =
        Environment.GetEnvironmentVariable("AQSAT_TEST_CONNECTION")
        ?? throw new InvalidOperationException(
            "AQSAT_TEST_CONNECTION is not set — the test suite refuses to guess a database and " +
            "must never fall back to the developer's real one.");

    public static string BaseDatabase { get; } =
        new SqlConnectionStringBuilder(BaseConnection).InitialCatalog;

    /// <summary>Connection the suite is currently pointed at (base DB outside a collection test).</summary>
    public static string CurrentConnection { get; private set; } = BaseConnection;

    public static string ConnectionFor(string collection)
    {
        var suffix = new string(collection.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        var builder = new SqlConnectionStringBuilder(BaseConnection)
        {
            InitialCatalog = $"{BaseDatabase}_{suffix}",
        };
        return builder.ConnectionString;
    }

    /// <summary>Switches the suite to this collection's database, creating/migrating/emptying it once.</summary>
    public static void Use(string collection)
    {
        var connection = ConnectionFor(collection);
        EnsurePrepared(connection);
        CurrentConnection = connection;
        Environment.SetEnvironmentVariable("AQSAT_TEST_CONNECTION", connection);
    }

    /// <summary>Returns to the base database so unit tests outside a collection keep working.</summary>
    public static void Reset()
    {
        CurrentConnection = BaseConnection;
        Environment.SetEnvironmentVariable("AQSAT_TEST_CONNECTION", BaseConnection);
    }

    private static void EnsurePrepared(string connection)
    {
        var database = new SqlConnectionStringBuilder(connection).InitialCatalog;
        lock (Gate)
        {
            if (!Prepared.Add(database)) { return; }

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlServer(connection)
                .AddInterceptors(new AgencySessionContextInterceptor())
                .Options;

            using var context = new AppDbContext(options);
            // A fresh collection database must be created and migrated on first use; an existing one
            // (previous run) is emptied so fixtures start from a known state.
            context.Database.Migrate();
            Wipe(context);
        }
    }

    /// <summary>
    /// Deletes the accumulation-prone tables. RLS and FK checks are disabled for the wipe: RLS
    /// otherwise filters DELETEs to zero rows (no AgencyContext) and the FK chain is deep enough that
    /// hand-ordering is brittle. Everything is re-enabled at the end.
    /// </summary>
    public static void Wipe(AppDbContext context) =>
        context.Database.ExecuteSqlRaw(
            "SET QUOTED_IDENTIFIER ON; " +
            "ALTER SECURITY POLICY AgencyAccessPolicy WITH (STATE = OFF); " +
            "EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL'; " +
            "DELETE FROM CommissionEntries; DELETE FROM MarketerRates; DELETE FROM ReminderLogs; " +
            "DELETE FROM CollectionContacts; " +
            "DELETE FROM Installments; DELETE FROM RenewalWatches; DELETE FROM Policies; " +
            "DELETE FROM Marketers; DELETE FROM OrgSettings; " +
            "DELETE FROM UserOrgRoles; DELETE FROM RolePermissions; DELETE FROM Roles; " +
            "DELETE FROM Users; DELETE FROM Organizations; DELETE FROM ApiIrSettings; " +
            "DELETE FROM PlatformPaymentSettings; " +
            "DELETE FROM AgencyStatsDaily; DELETE FROM CustomerPortalInvitations; " +
            "DELETE FROM CreditReports; DELETE FROM Banks; " +
            "DELETE FROM PortalInvitationTokenIndex; DELETE FROM ApiIrCallLogs; " +
            "DELETE FROM AlertOccurrences; DELETE FROM AlertRules; DELETE FROM SecurityEvents; " +
            "DELETE FROM EndpointStats; DELETE FROM MetricSamples; " +
            "DELETE FROM UpdateStageLogs; DELETE FROM UpdateRuns; DELETE FROM UpdatePackages; " +
            "EXEC sp_MSforeachtable 'ALTER TABLE ? CHECK CONSTRAINT ALL'; " +
            "ALTER SECURITY POLICY AgencyAccessPolicy WITH (STATE = ON);");
}

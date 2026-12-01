using System.Collections.Concurrent;
using Aqsat.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.Testing;

/// <summary>
/// One SQL Server database per xUnit collection. AQSAT_TEST_CONNECTION names the base database
/// (`AqsatTest` in CI, `AqsatE2E` locally) and the server; each collection derives
/// `&lt;base&gt;_&lt;collection&gt;` from it. Nothing here mutates process-wide state, so collections can
/// run in parallel: the API host gets its collection's connection from configuration
/// (<see cref="Aqsat.UnitTests.TestApiFactory"/>) and direct database tests ask for it explicitly.
/// </summary>
public static class TestDatabases
{
    private static readonly ConcurrentDictionary<string, byte> Prepared = new(StringComparer.OrdinalIgnoreCase);

    public static string BaseConnection { get; } =
        Environment.GetEnvironmentVariable("AQSAT_TEST_CONNECTION")
        ?? throw new InvalidOperationException(
            "AQSAT_TEST_CONNECTION is not set — the test suite refuses to guess a database and " +
            "must never fall back to the developer's real one.");

    public static string BaseDatabase { get; } =
        new SqlConnectionStringBuilder(BaseConnection).InitialCatalog;

    /// <summary>Connection string of a collection's database (created on first <see cref="Prepare"/>).</summary>
    public static string ConnectionFor(string collection)
    {
        var suffix = new string(collection.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return new SqlConnectionStringBuilder(BaseConnection)
        {
            InitialCatalog = $"{BaseDatabase}_{suffix}",
        }.ConnectionString;
    }

    /// <summary>
    /// Creates/migrates/empties this collection's database. Called once per collection by the
    /// collection fixture, which xUnit builds before any test class (several seed in their
    /// constructor).
    /// </summary>
    public static void Prepare(string collection)
    {
        // A second prepare wipes a database that the first collection's tests are still using — the
        // exact damage a duplicated `IClassFixture<ApiNFactory>` would do. Fail loudly instead.
        if (!Prepared.TryAdd(collection, 0))
        {
            throw new InvalidOperationException(
                $"Collection '{collection}' was already prepared in this run. The factory is a " +
                "collection fixture (WebApplicationFactoryCollection.cs): do not also declare " +
                "IClassFixture<ApiNFactory> — a second factory would wipe the database mid-run.");
        }

        using var context = CreateDbContext(ConnectionFor(collection));
        context.Database.Migrate(); // creates the database on first use
        Wipe(context);
    }

    public static AppDbContext CreateDbContext(string connection) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connection)
            .AddInterceptors(new AgencySessionContextInterceptor())
            .Options);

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

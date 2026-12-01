using Aqsat.Infrastructure.Persistence;
using Aqsat.UnitTests.Testing;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.UnitTests.DataModel;

/// <summary>
/// Points at a dedicated TEST database so RLS tests exercise the real SQL Server security policy,
/// not a fake/in-memory provider that wouldn't have RLS at all — while the suite's table wipes never
/// touch the developer's real `Aqsat` database. AQSAT_TEST_CONNECTION only names the server and the
/// BASE database; collection tests pass their collection and get that collection's database
/// (<see cref="Testing.TestDatabases.ConnectionFor"/>). Not every caller has an API host, so the
/// connection is a parameter, never process-wide state. No connection string with credentials lives
/// in source: set the variable before running, e.g. (PowerShell)
/// <code>$env:AQSAT_TEST_CONNECTION = 'Server=localhost;Database=AqsatTest;User Id=sa;Password=...;TrustServerCertificate=True'</code>
/// </summary>
internal static class TestDbContextFactory
{
    public static string ConnectionString => TestDatabases.BaseConnection;

    /// <summary>
    /// Context for a test class in an API collection: that collection's database, named explicitly
    /// so parallel collections never disagree about which database is "current".
    /// </summary>
    public static AppDbContext Create(string collection) =>
        TestDatabases.CreateDbContext(TestDatabases.ConnectionFor(collection));

    public static AppDbContext Create()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(ConnectionString)
            .AddInterceptors(new AgencySessionContextInterceptor())
            .Options;

        // No IFieldEncryptor anymore — national IDs are plaintext (owner decision 2026-08-28).
        return new AppDbContext(options);
    }

    /// <summary>Same server/credentials as the test connection, retargeted at another database
    /// (e.g. `master` for backup/restore assertions).</summary>
    public static string ConnectionTo(string databaseName)
    {
        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(ConnectionString)
        {
            InitialCatalog = databaseName,
        };
        return builder.ConnectionString;
    }
}

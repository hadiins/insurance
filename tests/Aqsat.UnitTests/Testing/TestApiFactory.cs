using Aqsat.UnitTests.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Aqsat.UnitTests;

/// <summary>
/// The API host for one test collection. It is a COLLECTION fixture (see
/// WebApplicationFactoryCollection.cs), so xUnit builds it once for the collection and injects it
/// into every test class in it — three hosts for the whole suite, not one per class.
///
/// The constructor also prepares that collection's database (create/migrate/empty), which therefore
/// always happens before any test class is constructed, including the classes that seed from their
/// own constructor.
///
/// The connection travels with the host through configuration rather than the process environment:
/// collections run in parallel, and nothing here mutates global state.
/// </summary>
public abstract class TestApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;

    protected TestApiFactory(string collection)
    {
        TestDatabases.Prepare(collection);
        _connectionString = TestDatabases.ConnectionFor(collection);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Every API test wants Development (Swagger/CORS on, no production guards); classes that
        // need more call WithWebHostBuilder themselves.
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = _connectionString,
            }));
    }
}

// One concrete type per collection: xUnit resolves collection fixtures by exact type, so a shared
// "current collection" static is neither needed nor safe once collections run in parallel.
public sealed class Api1Factory() : TestApiFactory(TestCollections.Api1);

public sealed class Api2Factory() : TestApiFactory(TestCollections.Api2);

public sealed class Api3Factory() : TestApiFactory(TestCollections.Api3);

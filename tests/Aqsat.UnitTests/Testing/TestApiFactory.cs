using Aqsat.UnitTests.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Aqsat.UnitTests;

/// <summary>
/// Hosts the API for one test collection, pointed at that collection's own database through
/// configuration instead of the process environment. Because the connection travels with the factory
/// instance, collections do not have to take turns: three hosts can run at once, each writing to its
/// own database.
///
/// The connection is supplied with <c>ConfigureAppConfiguration</c>, which WebApplicationFactory
/// applies while the host is built. Program.cs therefore never reads a connection from the
/// environment, and AddDbContext resolves the connection from configuration when the context is
/// created.
/// </summary>
public class TestApiFactory(string collection) : WebApplicationFactory<Program>
{
    private readonly string _connectionString = TestDatabases.ConnectionFor(collection);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Every API test wants Development (Swagger/CORS on, no production guards); classes that
        // need more call WithWebHostBuilder themselves.
        builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = _connectionString,
            }));
    }
}

// One concrete type per collection: xUnit resolves class fixtures by exact type, so a shared
// "current collection" static is neither needed nor safe once collections run in parallel.
public sealed class Api1Factory() : TestApiFactory(TestCollections.Api1);

public sealed class Api2Factory() : TestApiFactory(TestCollections.Api2);

public sealed class Api3Factory() : TestApiFactory(TestCollections.Api3);

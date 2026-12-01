using Aqsat.UnitTests.Testing;
using Xunit;

namespace Aqsat.UnitTests;

/// <summary>
/// WebApplicationFactory test classes are split into three collections, each with its own database.
/// The collection fixture creates/migrates/empties that database before any test class's
/// constructor — several classes seed there, so doing it from a BeforeAfterTestAttribute would be
/// too late.
///
/// Collections run in parallel: each host carries its own connection string through configuration
/// (Testing/TestApiFactory.cs) and no code writes the connection into the process environment.
/// Classes that only use the database directly sit in <see cref="TestCollections.Base"/>, which
/// keeps them serialized among themselves on the base database.
/// </summary>
[CollectionDefinition(TestCollections.Api1)]
public sealed class ApiCollection1 : ICollectionFixture<Api1DatabaseFixture>;

[CollectionDefinition(TestCollections.Api2)]
public sealed class ApiCollection2 : ICollectionFixture<Api2DatabaseFixture>;

[CollectionDefinition(TestCollections.Api3)]
public sealed class ApiCollection3 : ICollectionFixture<Api3DatabaseFixture>;

[CollectionDefinition(TestCollections.Base)]
public sealed class BaseCollection;

public sealed class Api1DatabaseFixture
{
    public Api1DatabaseFixture() => TestDatabases.Prepare(TestCollections.Api1);
}

public sealed class Api2DatabaseFixture
{
    public Api2DatabaseFixture() => TestDatabases.Prepare(TestCollections.Api2);
}

public sealed class Api3DatabaseFixture
{
    public Api3DatabaseFixture() => TestDatabases.Prepare(TestCollections.Api3);
}

public static class TestCollections
{
    public const string Api1 = "api-1";
    public const string Api2 = "api-2";
    public const string Api3 = "api-3";

    /// <summary>Tests that touch the database directly (no API host), sharing the base database.</summary>
    public const string Base = "base";
}

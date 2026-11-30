using Aqsat.UnitTests.Testing;
using Xunit;

namespace Aqsat.UnitTests;

/// <summary>
/// WebApplicationFactory test classes are split into three collections, each with its own database
/// (see Testing/TestDatabases.cs). The fixture runs before any test class's constructor — several
/// classes seed in their constructor, so switching the database from a BeforeAfterTestAttribute
/// would be too late (they would seed the base DB while the host used the collection DB).
/// Collections stay serialized (AssemblyInfo.cs) because the API host reads AQSAT_TEST_CONNECTION
/// from the process environment.
/// </summary>
[CollectionDefinition(TestCollections.Api1, DisableParallelization = true)]
public sealed class ApiCollection1 : ICollectionFixture<Api1DatabaseFixture>;

[CollectionDefinition(TestCollections.Api2, DisableParallelization = true)]
public sealed class ApiCollection2 : ICollectionFixture<Api2DatabaseFixture>;

[CollectionDefinition(TestCollections.Api3, DisableParallelization = true)]
public sealed class ApiCollection3 : ICollectionFixture<Api3DatabaseFixture>;

public sealed class Api1DatabaseFixture
{
    public Api1DatabaseFixture() => TestDatabases.Use(TestCollections.Api1);
}

public sealed class Api2DatabaseFixture
{
    public Api2DatabaseFixture() => TestDatabases.Use(TestCollections.Api2);
}

public sealed class Api3DatabaseFixture
{
    public Api3DatabaseFixture() => TestDatabases.Use(TestCollections.Api3);
}

public static class TestCollections
{
    public const string Api1 = "api-1";
    public const string Api2 = "api-2";
    public const string Api3 = "api-3";
}

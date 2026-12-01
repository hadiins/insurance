using Aqsat.UnitTests.Testing;
using Xunit;

namespace Aqsat.UnitTests;

/// <summary>
/// WebApplicationFactory test classes are split into three collections, each with its own database
/// and ONE API host. The factory is a collection fixture, so xUnit builds it once per collection and
/// injects it into every test class's constructor — 3 hosts for the whole suite instead of one per
/// class.
///
/// The factory's constructor creates/migrates/empties that collection's database, which happens
/// before any test class is constructed; several classes seed in their constructor, so a
/// BeforeAfterTestAttribute would run too late. Classes that need extra configuration still call
/// WithWebHostBuilder on the injected factory and get their own derived host.
///
/// Collections run in parallel: each host carries its own connection string through configuration
/// (Testing/TestApiFactory.cs) and no code writes the connection into the process environment.
/// Classes that only use the database directly sit in <see cref="TestCollections.Base"/>.
/// </summary>
[CollectionDefinition(TestCollections.Api1)]
public sealed class ApiCollection1 : ICollectionFixture<Api1Factory>;

[CollectionDefinition(TestCollections.Api2)]
public sealed class ApiCollection2 : ICollectionFixture<Api2Factory>;

[CollectionDefinition(TestCollections.Api3)]
public sealed class ApiCollection3 : ICollectionFixture<Api3Factory>;

[CollectionDefinition(TestCollections.Base)]
public sealed class BaseCollection;

public static class TestCollections
{
    public const string Api1 = "api-1";
    public const string Api2 = "api-2";
    public const string Api3 = "api-3";

    /// <summary>Tests that touch the database directly (no API host), sharing the base database.</summary>
    public const string Base = "base";
}

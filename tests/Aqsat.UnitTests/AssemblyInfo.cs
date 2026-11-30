using Xunit;

// The suite switches the process-wide AQSAT_TEST_CONNECTION between per-collection databases
// (Testing/TestDatabases.cs) because the API host reads it at startup. Running collections in
// parallel would let one collection's test start a host pointed at another collection's database,
// so every collection is serialized. Isolation comes from separate databases, not from luck.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

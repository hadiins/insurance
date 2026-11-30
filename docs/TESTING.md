# Testing the API and the UI

## Running the suite

The suite runs against **real SQL Server** (Row-Level Security is part of the product's security
boundary and cannot be exercised against an in-memory provider) and wipes its tables on every run.
Never point it at a database you care about.

```powershell
$env:AQSAT_TEST_CONNECTION = 'Server=localhost;Database=AqsatTest;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true'
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test.ps1 -Filter "FullyQualifiedName~OwnerBootstrap"
```

`scripts/test.ps1` sets `TMP`/`TEMP` to `<repo>/.tmp-test` (gitignored, recreated per run). The
xlsx export/import tests use ClosedXML, which writes temp files through `TMP`/`TEMP`; on hosts where
the OS temp folder is not writable those tests fail even though nothing is wrong with the code.

CI (`.github/workflows/ci.yml`) runs the same suite on Linux against a SQL Server service container.

## Databases: one per collection

API test classes are split into three collections (`api-1`, `api-2`, `api-3`, see
`WebApplicationFactoryCollection.cs`). Each collection gets its **own database**, named
`<AQSAT_TEST_CONNECTION database>_<collection>` (e.g. `AqsatE2E_api2`): it is created, migrated and
emptied once, by the collection fixture, before any test class constructor runs
(`Testing/TestDatabases.cs`).

Consequences:

- A collection can only see data its own tests created, so no test depends on execution order or
  on another area's leftovers.
- Collections are still **serialized** (`parallelizeTestCollections: false` in
  `xunit.runner.json`): the API host reads
  `AQSAT_TEST_CONNECTION` from the process environment when it starts, and the collection fixture
  swaps that variable. Parallel collections would hand one collection's host another collection's
  database.
- The base database is migrated and emptied once at assembly load for the few unit tests that do
  not join a collection.
- The fixture (`DevSeeder`) uses random mobiles/role suffixes so repeated runs never collide;
  the browser demo (`SeedBrowserDemoAsync`) uses fixed ones on purpose.

If a new test class boots the API, put it in one of the three collections
(`[Collection(TestCollections.ApiN)]`); it then gets that collection's database automatically.
Adding a fourth area? Add a collection + fixture in `WebApplicationFactoryCollection.cs` rather
than sharing a database with an unrelated area.

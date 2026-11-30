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

## Shared-database contract

Every test class that boots the API joins the `WebApplicationFactory` collection, which is
**serialized** and shares one test database. That keeps startup cost low, but it means tests must not
assume they are the only writer:

- A test may only rely on state **it created itself**. Do not assume an owner, an agency or a
  fixture user already exists — another test may have changed it. If a test depends on "fresh
  install" state, it must reset it explicitly (see
  `OwnerBootstrapEndpointTests.ResetOwnerBootstrapStateAsync`, which strips every role and
  membership holding `Platform.Owner` before bootstrapping).
- Tests that mutate identity/global tables should clean up or reset the affected rows so the next
  test is unaffected, rather than relying on an order the runner does not guarantee.
- The fixture (`DevSeeder`) uses random mobiles/role suffixes so repeated runs never collide;
  the browser demo (`SeedBrowserDemoAsync`) uses fixed ones on purpose.

## Known follow-up

Per-collection databases (or schemas) are the next isolation step: the collection-level database is
currently shared by all ~75 API test classes, so any global-state test must reset explicitly. That
refactor is tracked but deliberately not mixed into feature work.

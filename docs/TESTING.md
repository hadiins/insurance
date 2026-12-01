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

**Collections run in parallel.** Each API host is a `TestApiFactory` (`Testing/TestApiFactory.cs`)
that supplies its collection's connection string through configuration; `Program.cs` never reads a
connection from the environment and never writes one into it, so three hosts can run at once without
racing. `AQSAT_TEST_CONNECTION` therefore only names the **server and the base database** — it is the
one input the whole run shares.

Consequences:

- A collection can only see data its own tests created, so no test depends on execution order or
  on another area's leftovers.
- Tests that touch the database directly ask for the collection explicitly:
  `TestDbContextFactory.Create(TestCollections.Api2)`. There is no "current database" static, by
  design — that is what made parallel collections unsafe before.
- Classes that only use the database directly (no API host) sit in `TestCollections.Base`; xUnit
  runs one collection's classes one after another, so they share the base database the way they
  always did, in parallel with the three API collections.
- The base database is migrated and emptied once at assembly load.
- The fixture (`DevSeeder`) uses random mobiles/role suffixes so repeated runs never collide;
  the browser demo (`SeedBrowserDemoAsync`) uses fixed ones on purpose.
- Test hosts log to the console only: several hosts writing one rolling log file in the same
  process would contend for the handle.

### Why the folder is seeded per test, not once per collection

`DevSeeder.SeedAuthFixtureAsync` was measured at ~763 ms per call, and the suite calls it more than
100 times — roughly 80 s of the run. 72% of that call was a single PBKDF2 hash (550 ms), not the
database: 10 empty `SaveChanges` round-trips cost 36 ms in total. Two changes followed the
measurement:

- the hash is computed once per process (`FixturePasswordHash`) — the fixture users all share one
  password, so a shared hash changes nothing the tests exercise (~763 ms → ~170 ms);
- the seeder now uses navigation properties (`Organization.Parent`, `RolePermission.Role`,
  `UserOrgRole.User/Organization/Role`) so EF orders the inserts itself: organizations, then
  roles + permissions + users + memberships go in one `SaveChanges` each instead of three and four
  (~170 ms → ~75 ms). Cash boxes and bank accounts stay two round-trips because RLS scopes them by
  agency, and one `AgencyContext` cannot cover both agencies.

Seeding once per collection was considered and rejected: the fixture is **mutable** test data. Tests
clear an agency's data (`ClearAgencyDataEndpointTests`), reset the owner and its password
(`OwnerBootstrapEndpointTests`), change a seeded user's password (`ChangePasswordEndpointTests`) and
delete seeded customers/users. One shared fixture would let those tests break every later test in the
collection — the cross-test coupling the per-collection databases exist to remove. The remaining
seeding cost is real database writes, and each test needs its own copy of them.

If a new test class boots the API, put it in one of the three collections
(`[Collection(TestCollections.ApiN)]`) and take `ApiNFactory` as a constructor parameter. The factory
is the collection fixture, so xUnit builds **one host per collection** (three for the suite) and
injects it into every class in that collection — do not add `IClassFixture<ApiNFactory>`, which would
build another host per class. A class that needs extra host configuration calls
`factory.WithWebHostBuilder(...)` and pays for its own derived host. Adding a fourth area? Add a
constant, a collection definition and an `ApiNFactory` rather than sharing a database with an
unrelated area.

## Frontend unit tests (Vitest)

```bash
cd src/aqsat-web
npm run test
```

`src/**/*.test.ts` only (`vitest.config.ts` excludes the Playwright specs). This is where the
formatting rules live — `money()` is Persian digits, «٬» grouping and an explicit minus sign
(U+2212) before the digits — because those are not browser behaviour. CI runs it in the `web` job.

## Browser tests (Playwright)

```bash
cd src/aqsat-web
npm run e2e
```

Nothing has to be running: `playwright.config.ts` starts both servers as `webServer` entries —
`scripts/e2e-api.ps1` (Windows) / `scripts/e2e-api.sh` (Linux, CI) reseeds the demo database
`AqsatUI` and then serves the API on 5027 in the foreground, and Vite starts on 5173. Playwright
owns those processes and stops them when the run ends. `CI=true` makes both start even when
something already answers on the ports; otherwise an existing dev server is reused and its database
is left alone.

- `E2E_BASE_URL` points the run at an already-running stack and skips `webServer` entirely.
- `E2E_CHANNEL` picks the browser (default `msedge` locally because the bundle is not installed;
  CI uses `chromium`).
- The specs only rely on the fixed demo fixture (one customer, three policies, five installments),
  so a reseed never invalidates them.

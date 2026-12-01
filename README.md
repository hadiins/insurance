# دفتر اقساط (Aqsat)

Installment management & collection system for Iranian insurance agencies. See
[`docs/PHASE-1-SPEC.md`](docs/PHASE-1-SPEC.md) for the product spec and [`CLAUDE.md`](CLAUDE.md)
for the non-negotiable engineering rules — read both before changing anything here.

## Stack

ASP.NET Core 8 · EF Core · SQL Server · Hangfire · SignalR · React + Vite + TypeScript. See
`CLAUDE.md` for why these and not the obvious alternatives.

## Local development

```bash
# Backend — needs SQL Server LocalDB (Windows) or a local SQL Server instance
dotnet ef database update --project src/Aqsat.Infrastructure --startup-project src/Aqsat.Api
dotnet run --project src/Aqsat.Api --urls http://localhost:5027

# Frontend — proxies /api and /hubs to :5027 (see src/aqsat-web/vite.config.ts)
cd src/aqsat-web && npm install && npm run dev
```

Dev-only secrets (connection string, `Jwt:Key`, `Encryption:NationalIdKey`,
`Platform:BootstrapSecret`) are **not** in the repo — set them once via user-secrets:

```bash
dotnet user-secrets set "ConnectionStrings:Default" "Server=localhost;Database=Aqsat;User Id=sa;Password=<yours>;TrustServerCertificate=True;MultipleActiveResultSets=true" --project src/Aqsat.Api
dotnet user-secrets set "Jwt:Key" "$(openssl rand -base64 48)" --project src/Aqsat.Api
dotnet user-secrets set "Encryption:NationalIdKey" "$(openssl rand -base64 32)" --project src/Aqsat.Api
dotnet user-secrets set "Platform:BootstrapSecret" "<one-time-secret>" --project src/Aqsat.Api
```

Run the test suite with `AQSAT_TEST_CONNECTION` naming a dedicated test server/database — it
exercises real SQL Server, including Row-Level Security, so it will not pass against an
in-memory provider, and it creates, migrates and wipes `AqsatTest_api1..3` next to it (never point
it at your real database):

```bash
$env:AQSAT_TEST_CONNECTION = 'Server=localhost;Database=AqsatTest;User Id=sa;Password=<yours>;TrustServerCertificate=True;MultipleActiveResultSets=true'
dotnet test tests/Aqsat.UnitTests/Aqsat.UnitTests.csproj
```

On Windows prefer `scripts/test.ps1`, which also pins `TMP`/`TEMP` to a writable, gitignored
`.tmp-test/` folder (ClosedXML's xlsx tests fail when the OS temp folder is not writable):

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test.ps1
# extra arguments go to dotnet test, e.g. -Filter "FullyQualifiedName~OwnerBootstrap"
```

### Browser-walkthrough database (`AqsatUI`)

The demo database used for clicking through the UI (two agencies with a dual-agency manager, a
separate Headquarters platform owner, and one customer holding two installment policies) is
rebuilt from scratch with one command instead of a throwaway test:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/reseed-ui-db.ps1
```

It stops the API, drops `AqsatUI`, seeds it through `src/Aqsat.DemoSeed`
(`DevSeeder.SeedBrowserDemoAsync`), then starts the API on `http://127.0.0.1:5027`. `-SkipApiStart`
seeds without starting the API; `-Database` / `-ApiPort` retarget it; `-WhatIf` only reports what
would happen; real/shared database names need an explicit `-Force`. Run the script directly in a
terminal, not inside a pipe — the API keeps running after the script reports the database is ready.

The demo logins are fixed (password `Passw0rd!1` for all) so they survive a reseed:

| Role | Mobile |
| --- | --- |
| Agency manager (two agencies) | `09120000001` |
| Platform owner (Headquarters) | `09120000002` |
| Agency staff (no Payment.Write) | `09120000003` |

The demo data is one customer with three policies — `UI-TARGET-01` (3 installments), `UI-OLDER-01`
(overdue) and `UI-VOID-01` (cancelled, settled) — and `Aqsat.DemoSeed` fails (exit code 4) if that
contract ever stops holding.

## Deployment

### Build

One image serves both API and frontend — `src/Aqsat.Api/Dockerfile` is a three-stage build: builds
the Vite frontend, publishes the API, then copies the frontend's `dist/` into the API's `wwwroot`
so a single container answers both `/api/*` and everything else (the SPA).

```bash
docker compose -f docker-compose.prod.yml build
```

### Run

```bash
cp .env.example .env   # fill in real values — see the table below
docker compose -f docker-compose.prod.yml --env-file .env up -d
```

**Backup permissions are initialized automatically.** The one-shot `backup-init` service sets
ownership of the backup directory to SQL Server's UID `10001` and shared GID `20001`, with mode
`2770` (setgid, no access for others). SQL Server waits for successful initialization; API and
Updater wait for SQL Server health. All three services join group `20001` and remain non-root.
Only the initializer runs as root, without networking, the database volume, or Docker socket.
It changes the directory permissions only, not existing backup contents. API retention cleanup
can delete SQL-created files because deletion requires write permission on the directory.

When upgrading an existing deployment, recreate the services with Compose so their supplemental
groups are applied; merely restarting old containers does not update their group membership.
Do not rerun the old manual `chown mssql:mssql` command: it removes the shared directory group.
If initialization fails, inspect `docker compose -f docker-compose.prod.yml logs backup-init`;
SQL Server intentionally stays blocked rather than starting with broken backup permissions.

**First run only:** create the least-privilege login the app connects as — `sa` stays for
emergency/break-glass use and the container healthcheck only, never in the app's connection
string:

```bash
docker compose -f docker-compose.prod.yml exec sqlserver /opt/mssql-tools18/bin/sqlcmd -C \
  -U sa -P "$SA_PASSWORD" -Q "CREATE LOGIN [$(grep DB_USER .env | cut -d= -f2)] WITH PASSWORD='$(grep DB_PASSWORD .env | cut -d= -f2)';"
docker compose -f docker-compose.prod.yml exec sqlserver /opt/mssql-tools18/bin/sqlcmd -C \
  -U sa -P "$SA_PASSWORD" -Q "CREATE DATABASE [Aqsat]; ALTER AUTHORIZATION ON DATABASE::Aqsat TO [$(grep DB_USER .env | cut -d= -f2)];"
```

`sqlserver`'s port is **not** published to the host — only the `api` container can reach it, over
the private compose network. `api` publishes `8080`; put a reverse proxy (TLS termination, your own
domain) in front of it for anything beyond local testing.

### Environment variables

| Variable | Required | Purpose |
|---|---|---|
| `SA_PASSWORD` | yes | SQL Server `sa` password — used only by the container healthcheck and the one-time setup below; the app never connects as `sa` |
| `DB_USER` / `DB_PASSWORD` | yes | The least-privilege login `api` and `updater` connect as — owns the `Aqsat` database only, no server-level privileges |
| `JWT_KEY` | yes | Signs auth tokens. Generate with `openssl rand -base64 48`; rotating it invalidates every active session |
| `NATIONAL_ID_KEY` | no | **Legacy only.** National IDs are stored as PLAINTEXT by deliberate owner decision (2026-08-28, CLAUDE.md rule 12) because the national ID is the issuance wizard's entry key and must stay directly queryable. A keyed HMAC `NationalIdHash` is still maintained alongside it for dedupe and audit. This key is needed ONLY to decrypt the old `NationalIdEncrypted` columns during the one-time `NationalIdPlaintextBackfillJob` on first startup; set the pre-2026-08-28 value if you are upgrading such a database, and it can be dropped once the backfill has run |
| `API_IR_KEY` | no | api.ir API key. Leave unset and every call routes to `/api/Sandbox/Echo` (CLAUDE.md's "ask before calling a paid endpoint outside Sandbox") |
| `API_IR_ALLOW_PAID` | no, default `false` | Set `true` only once an agency has a real, funded api.ir key — this is the switch that turns on real per-call billing (SMS, Shahkar, ChequeColor; see `docs/PHASE-1-SPEC.md` §6 for the price list) |
| `BACKUP_RETENTION_DAYS` | no, default `14` | How many days of daily `.bak` files (local AND the Drive offsite copies) are kept |
| `BACKUP_ENCRYPTION_KEY` / `BACKUP_OFFSITE_FOLDER_ID` / `BACKUP_OFFSITE_SERVICE_ACCOUNT_JSON` | only for the Drive offsite leg | All three opt-in: leave unset and backups stay local-only. Key = base64 of 32 bytes (`openssl rand -base64 32`, stored OFF the server); folder = Drive folder ID shared with the service-account email; JSON = the service-account key inline or a mounted file path — see `.env.example` and "Backup & restore" below |
| `BACKUP_RETENTION_DAYS` | no, default `14` | How long `DatabaseBackupJob` keeps old `.bak` files before deleting them |
| `UPDATER_SHARED_TOKEN` | only if using `updater` | Bearer token `Aqsat.Updater` requires on every request (`X-Updater-Token` header) — see "Update service" below |
| `UPDATER_SIGNING_PUBLIC_KEY_PEM` | only if using `updater` | RSA public key (PEM) `Aqsat.Updater` verifies release package signatures against |
| `APP_VERSION` | yes (at build time) | Release version (e.g. `1.0.0`) stamped into the api image when it is BUILT — the update panel reads it from the image itself, never from runtime env. Unstamped images report `unknown` and refuse version-gated packages |
| `DOCKER_GID` | no, default `999` | GID of the host's `/var/run/docker.sock` owning group (`stat -c '%g' /var/run/docker.sock`) — the `updater` image joins this group at build time so it never runs as root. Rebuild with `DOCKER_GID=<gid> docker compose -f docker-compose.prod.yml build updater` if your host differs, or updates fail with "Permission denied" on the socket |

Non-env-var settings worth knowing (in `appsettings.*.json`, overridable via environment):
- `Deployment:KnownProxies` — JSON array of reverse-proxy IPs trusted for X-Forwarded-For/Proto
  (rate limiting and audit IP attribution depend on it; default trusts loopback only)
- `Deployment:KnownNetworks` — JSON array of reverse-proxy CIDR blocks, the form a containerised proxy
  actually has (its IP changes on every recreate). `docker-compose.prod.yml` sets this to Docker's
  private `172.16.0.0/12` so a same-host proxy behind which every client would otherwise collapse to a
  single IP keeps per-client rate limiting and per-actor audit IPs. Nothing outside the listed ranges is
  trusted, so X-Forwarded-For still cannot be spoofed from the internet.
- `Security:PasswordIterations` — PBKDF2 cost for NEW password hashes (default `600000`; dev/test
  lowers it purely for suite speed). Existing hashes keep their stored count, so lowering it never
  weakens already-hashed passwords

Never commit a real `.env` — it holds the encryption key.

### What starts automatically

On boot, before serving any request, the `api` container:

1. Acquires a SQL Server advisory lock (`sp_getapplock`) so two replicas starting at once can't
   race each other applying migrations, then applies any pending EF Core migrations
   (`Deployment:ApplyMigrationsOnStartup`, default `true` — set `false` in `appsettings.Production.json`
   if you'd rather apply migrations out-of-band before a blue/green cutover).
2. Registers Hangfire's recurring jobs: settlement-deadline recalculation, presence/lock sweep,
   SMS/renewal reminders, and the daily 03:00 database backup.

Both steps are wrapped so a database that isn't reachable yet at startup logs an error and lets the
API keep starting, rather than crashing the whole process (docs/TASKS.md Task 19's hardening pass —
this exact failure mode was found and fixed by testing it directly).

### Backup & restore

Backups run daily and automatically. **Restoring one has an actual tested procedure** —
[`docs/RESTORE-RUNBOOK.md`](docs/RESTORE-RUNBOOK.md) — not just a `BACKUP DATABASE` line and a
hope. Read it before you need it, not during an incident.

After the local `.bak` lands, an opt-in offsite leg seals it with AES-256-GCM (key =
`Backup:EncryptionKey`, stored OFF the server — losing it makes every offsite copy
unrecoverable, by design) and pushes the ciphertext-only `.enc` to a Google Drive folder via a
resumable Drive v3 upload with service-account auth (`IOffsiteBackupUploader`, registered as a
typed `HttpClient` in `DependencyInjection`). With `Backup:Offsite:FolderId` unset it no-ops;
remote files older than the same retention window are trashed (recoverable for 30 days).
`src/Aqsat.BackupDecrypt` is the standalone decrypt tool for the restore path, and the full
decrypt-then-restore walkthrough is RESTORE-RUNBOOK step 1b.

## Update service (`Aqsat.Updater`)

**Deferred by default** — `docs/TASKS.md`/`docs/UPDATE-SYSTEM.md` both recommend skipping this
until you're running multiple servers or ~20 customers; a manual `docker compose pull && up -d` is
enough before that. The `updater` service in `docker-compose.prod.yml` only starts if you bring it
up explicitly (`docker compose -f docker-compose.prod.yml up -d updater`) and configure the two
`UPDATER_*` env vars above — omit them and nothing about normal operation changes.

The security model is one strict rule: **`api` never has Docker socket access, only `updater`
does.** They're separate images built from separate Dockerfiles with no shared code — `updater`
doesn't reference any of `Aqsat.Api`'s project files, so there's no path by which a vulnerability in
the internet-facing API could reach the host through it. `updater` has no published port either; it
only accepts requests from `api`, authenticated by `X-Updater-Token`, and only ever executes a
narrow API (`GET /status`, `POST /update`, `POST /rollback`, `GET /progress/{id}`) — never an
arbitrary command, never an arbitrary uploaded file. A package whose signature doesn't verify
against `UPDATER_SIGNING_PUBLIC_KEY_PEM` is rejected outright.

The update panel (`Platform.Owner` + SMS-based 2FA, live SignalR progress, a 60-second maintenance
warning broadcast to every active user, automatic rollback on a failed health check, history) lives
in the main API under `/api/platform/updates` and the frontend's "به‌روزرسانی سیستم" page — visible
only to users whose role carries `Platform.Owner`, which nothing seeds by default in production
(`DevSeeder`'s test fixture grants it purely for exercising these endpoints in tests). It's the only
part of the main app that talks to `updater` at all, over plain HTTP with the same shared token.

`UpdatePackage` rows come from `scripts/release/` — build, sign, and register a release with
`docs/RELEASE-RUNBOOK.md`'s procedure, or in one command on the server itself with
`scripts/release/publish-local.sh` (build → push to a loopback registry → sign → register; the
full single-server walkthrough is [`docs/UPDATE-TEST-RUNBOOK.md`](docs/UPDATE-TEST-RUNBOOK.md)).
You can also hit `POST /api/platform/updates/register` and
`POST /api/platform/updates/packages/{id}/yank` directly, if you're scripting your own pipeline
instead. The signature is checked twice, independently: once by `Aqsat.Api` before a package is
even allowed into the catalog, again by `Aqsat.Updater` immediately before it applies one.

## Data residency

Per `CLAUDE.md`: this product's data must stay hosted in Iran. Whatever host runs
`docker-compose.prod.yml`, and wherever `.bak` files get copied to for offsite storage, that
constraint applies to both.

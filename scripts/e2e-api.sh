#!/usr/bin/env bash
# Playwright API `webServer` entry on Linux (CI): seed the demo database and run the API in the
# foreground so Playwright owns the process and stops it when the run ends.
#
# The CI service container starts empty, so there is nothing to drop; on a developer machine use
# scripts/reseed-ui-db.ps1, which drops AqsatUI first (DemoSeed refuses a non-empty database).
#
# E2E_CONNECTION overrides the connection string; E2E_API_PORT the port (default 5027, the one Vite
# proxies /api to). The keys below are demo-only values for fake fixture data.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
connection="${E2E_CONNECTION:-Server=localhost;Database=AqsatUI;User Id=sa;Password=Ci-Sa-Password-9!;TrustServerCertificate=True;MultipleActiveResultSets=true}"

dotnet run --project "$root/src/Aqsat.DemoSeed" --no-launch-profile -- "$connection"

export ASPNETCORE_ENVIRONMENT=Development
export RateLimiting__Unlimited=true
export ConnectionStrings__Default="$connection"
export Jwt__Key='ui-walkthrough-signing-key-0123456789abcdefghijklmnopqrstuvwxyz'
export Encryption__NationalIdKey='AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8='

exec dotnet run --project "$root/src/Aqsat.Api" --no-launch-profile -- --urls "http://127.0.0.1:${E2E_API_PORT:-5027}"

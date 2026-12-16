#Requires -Version 5.1
<#
.SYNOPSIS
  Runs the API for the Playwright suite against a freshly seeded demo database.
.DESCRIPTION
  playwright.config.ts starts this script as its API `webServer` entry. It reseeds the demo database
  (through scripts/reseed-ui-db.ps1, which also stops whatever was listening on the port) and then
  runs the API in the FOREGROUND, so Playwright owns the process and shuts it down when the run ends.
  Starting a detached server here instead would leave an orphan process behind after every run.

  The demo logins are fixed by DevSeeder (DemoManagerMobile / DemoOwnerMobile), so the specs stay
  valid across reseeds.
.PARAMETER Database
  Demo database name. Default AqsatUI.
.PARAMETER ApiPort
  Port the API listens on. Default 5027 — the port Vite proxies /api to.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/e2e-api.ps1
#>
param(
  [string]$Database = 'AqsatUI',
  [int]$ApiPort = 5027
)

$ErrorActionPreference = 'Stop'
$RootDir = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)

& (Join-Path $RootDir 'scripts/reseed-ui-db.ps1') -Database $Database -SkipApiStart

# Same demo-only keys as reseed-ui-db.ps1: fake fixture data, local/CI walkthrough only.
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:RateLimiting__Unlimited = 'true'
$env:ConnectionStrings__Default = "Server=localhost;Database=$Database;Integrated Security=True;TrustServerCertificate=True;MultipleActiveResultSets=true"
$env:Jwt__Key = 'ui-walkthrough-signing-key-0123456789abcdefghijklmnopqrstuvwxyz'
$env:Encryption__NationalIdKey = 'AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8='

& dotnet run --project (Join-Path $RootDir 'src/Aqsat.Api') --no-launch-profile -- --urls "http://127.0.0.1:$ApiPort"
exit $LASTEXITCODE

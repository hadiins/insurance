#Requires -Version 5.1
<#
.SYNOPSIS
  Rebuild the AqsatUI browser-walkthrough database from the current dev fixture.
.DESCRIPTION
  Stops the API listening on -ApiPort, drops and recreates <Database>, seeds it through
  src/Aqsat.DemoSeed (DevSeeder.SeedBrowserDemoAsync: auth fixture + one customer with two
  installment policies), then starts the API against it again.

  This is the repeatable replacement for the throwaway xunit test that used to be created by hand
  whenever the demo database needed a fresh fixture. The seeded accounts are printed at the end.
.PARAMETER Database
  Target database name (alphanumeric/underscore only). Default AqsatUI.
.PARAMETER ApiPort
  Port the API listens on. Default 5027 (the port the Vite dev server proxies to).
.PARAMETER SkipApiStart
  Seed only; do not start the API afterwards.
.PARAMETER Force
  Allow dropping a database whose name is normally off-limits (Aqsat, AqsatDemo,
  AqsatE2E/AqsatTest, master/model/msdb/tempdb). Needed only for a deliberate demo reset.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/reseed-ui-db.ps1
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
  [string]$Database = 'AqsatUI',
  [int]$ApiPort = 5027,
  [int]$WaitSeconds = 120,
  [switch]$SkipApiStart,
  [switch]$Force
)

$ErrorActionPreference = 'Stop'
$RootDir = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)

if ($Database -notmatch '^[A-Za-z0-9_]+$') {
  throw "Database name must be alphanumeric/underscore: $Database"
}

# This script DROPS a database. A typo (-Database Aqsat) must not be able to destroy the dev or a
# real database, so known real/system names need an explicit -Force.
$protectedNames = @('master', 'model', 'msdb', 'tempdb', 'Aqsat', 'AqsatDemo', 'AqsatE2E', 'AqsatTest')
if (-not $Force -and $protectedNames -contains $Database) {
  throw "Refusing to drop/recreate '$Database' without -Force (it is a real or shared database, not the demo one)."
}

if (-not $PSCmdlet.ShouldProcess($Database, 'Drop, reseed and restart the API')) {
  return
}

$server = 'Server=localhost;Integrated Security=True;TrustServerCertificate=True;MultipleActiveResultSets=true'
$conn = "$server;Database=$Database"

# 1) Stop the API: a drop cannot proceed while the app holds connections. Kill the Aqsat.Api
#    process tree and whatever is actually listening on the port, then wait for the port to free.
Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" -ErrorAction SilentlyContinue |
  Where-Object { $_.CommandLine -like '*Aqsat.Api*' } |
  ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

$deadline = (Get-Date).AddSeconds(20)
while ((Get-Date) -lt $deadline) {
  $listeners = Get-NetTCPConnection -LocalPort $ApiPort -State Listen -ErrorAction SilentlyContinue
  if (-not $listeners) { break }
  $listeners | ForEach-Object { Stop-Process -Id $_.OwningProcess -Force -ErrorAction SilentlyContinue }
  Start-Sleep -Seconds 1
}
if (Get-NetTCPConnection -LocalPort $ApiPort -State Listen -ErrorAction SilentlyContinue) {
  throw "Port $ApiPort is still in use - stop the process holding it and rerun."
}
Write-Host "API stopped (port $ApiPort free)."

# 2) Drop the demo database (if it exists).
$master = New-Object System.Data.SqlClient.SqlConnection("$server;Database=master")
$master.Open()
try {
  $cmd = $master.CreateCommand()
  $cmd.CommandText = "IF DB_ID(N'$Database') IS NOT NULL BEGIN ALTER DATABASE [$Database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$Database]; END"
  $cmd.ExecuteNonQuery() | Out-Null
} finally {
  $master.Close()
}
Write-Host "Dropped database (if present): $Database"

# 3) Seed it through the operator tool, not a test project.
$seedProject = Join-Path $RootDir 'src/Aqsat.DemoSeed'
$seedOutput = & dotnet run --project $seedProject --no-launch-profile -- $conn 2>&1
$seedExit = $LASTEXITCODE
$seedOutput | Write-Host
if ($seedExit -ne 0) {
  throw "Demo seed failed with exit code $seedExit"
}

# 4) Start the API against the fresh database.
if (-not $SkipApiStart) {
  $logDir = Join-Path $RootDir '.logs'
  New-Item -ItemType Directory -Force -Path $logDir | Out-Null
  $outLog = Join-Path $logDir 'backend-ui.log'
  $errLog = Join-Path $logDir 'backend-ui.err.log'

  # Demo-only signing/encryption keys: fake fixture data, local walkthrough only.
  $env:ASPNETCORE_ENVIRONMENT = 'Development'
  $env:ConnectionStrings__Default = $conn
  $env:Jwt__Key = 'ui-walkthrough-signing-key-0123456789abcdefghijklmnopqrstuvwxyz'
  $env:Encryption__NationalIdKey = 'AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8='

  $api = Start-Process -FilePath 'dotnet' `
    -ArgumentList @('run', '--project', (Join-Path $RootDir 'src/Aqsat.Api'), '--no-launch-profile', '--', '--urls', "http://127.0.0.1:$ApiPort") `
    -WorkingDirectory $RootDir `
    -RedirectStandardOutput $outLog `
    -RedirectStandardError $errLog `
    -WindowStyle Hidden `
    -PassThru
  Write-Host "Starting API (PID $($api.Id)), log: $outLog"

  $deadline = (Get-Date).AddSeconds($WaitSeconds)
  $healthy = $false
  while ((Get-Date) -lt $deadline) {
    try {
      $r = Invoke-WebRequest -Uri "http://127.0.0.1:$ApiPort/health" -UseBasicParsing -TimeoutSec 3
      if ($r.StatusCode -eq 200) { $healthy = $true; break }
    } catch {}
    Start-Sleep -Seconds 2
  }
  if (-not $healthy) {
    throw "API did not become healthy within $WaitSeconds seconds - check $errLog"
  }
  Write-Host "API up: http://127.0.0.1:$ApiPort (DB: $Database)"
}

Write-Host "Done. Log in with the manager/owner mobiles printed above (password: Passw0rd!1)."

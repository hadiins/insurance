#Requires -Version 5.1
<#
.SYNOPSIS
  Launch the API against a dedicated AqsatDemo database (never the real Aqsat dev DB).
.DESCRIPTION
  Kills every leftover Aqsat backend process/window first (a killed PowerShell window
  leaves its dotnet child orphaned and still holding port 5027 â€” that bit us once),
  then starts the backend in a persistent window with ConnectionStrings:Default
  rewritten to Database=AqsatDemo. Waits for BOTH /health and the AqsatDemo database
  to actually exist (proof the migration ran against the demo DB, not the old one).
#>
[CmdletBinding()]
param([int]$WaitSeconds = 150)

$ErrorActionPreference = 'Stop'
$RootDir = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$LogDir = Join-Path $RootDir '.logs'
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null
$BackendLog = Join-Path $LogDir 'backend-demo.log'

Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" -ErrorAction SilentlyContinue |
  Where-Object { $_.CommandLine -like '*Aqsat-Backend*' } |
  ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Get-CimInstance Win32_Process -Filter "Name='dotnet.exe'" -ErrorAction SilentlyContinue |
  Where-Object { $_.CommandLine -like '*Aqsat.Api*' } |
  ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep -Seconds 2

$secrets = @{}
foreach ($line in (dotnet user-secrets list --project (Join-Path $RootDir 'src/Aqsat.Api'))) {
  if ($line -match '^([^ ]+) = (.*)$') { $secrets[$Matches[1]] = $Matches[2] }
}
$dbConn = $secrets['ConnectionStrings:Default'] -replace 'Database=Aqsat;', 'Database=AqsatDemo;'
if ($dbConn -notlike '*AqsatDemo*') { throw 'connection-string override to AqsatDemo failed' }

function Q([string]$v) { return ($v -replace "'", "''") }

$envStamp = '$env:ASPNETCORE_ENVIRONMENT=''Development''; '
$envStamp += ('$env:ConnectionStrings__Default=''' + (Q $dbConn) + '''; ')
$envStamp += ('$env:Jwt__Key=''' + (Q $secrets['Jwt:Key']) + '''; ')
$envStamp += ('$env:Encryption__NationalIdKey=''' + (Q $secrets['Encryption:NationalIdKey']) + '''; ')
$envStamp += ('$env:Platform__BootstrapSecret=''' + (Q $secrets['Platform:BootstrapSecret']) + '''; ')

$inner = 'dotnet run --project src/Aqsat.Api --urls http://localhost:5027 --no-launch-profile'
$wrapped = '$Host.UI.RawUI.WindowTitle = ''Aqsat-Backend-Demo''; [Console]::OutputEncoding = [Text.Encoding]::UTF8; try { Stop-Transcript | Out-Null } catch {}; Start-Transcript -Path ''' + (Q $BackendLog) + ''' -Force | Out-Null; ' + $envStamp + $inner

$psi = New-Object Diagnostics.ProcessStartInfo
$psi.FileName = 'powershell'
$psi.Arguments = '-NoExit -Command "' + $wrapped.Replace('"', '""') + '"'
$psi.WorkingDirectory = $RootDir
$psi.UseShellExecute = $true
[Diagnostics.Process]::Start($psi) | Out-Null
Write-Host "Started Aqsat-Backend-Demo (log: $BackendLog)"

$deadline = (Get-Date).AddSeconds($WaitSeconds)
$healthOk = $false
$dbOk = $false
while ((Get-Date) -lt $deadline -and (-not ($healthOk -and $dbOk))) {
  if (-not $healthOk) {
    try {
      $r = Invoke-WebRequest -Uri 'http://localhost:5027/health' -UseBasicParsing -TimeoutSec 3
      if ($r.StatusCode -eq 200) { $healthOk = $true }
    } catch {}
  }
  if (-not $dbOk) {
    try {
      $c = New-Object System.Data.SqlClient.SqlConnection('Server=localhost;Integrated Security=True;TrustServerCertificate=True')
      $c.Open()
      $cmd = $c.CreateCommand()
      $cmd.CommandText = "SELECT COUNT(*) FROM sys.databases WHERE name='AqsatDemo'"
      $n = [int]$cmd.ExecuteScalar()
      $c.Close()
      if ($n -gt 0) { $dbOk = $true }
    } catch {}
  }
  Start-Sleep -Seconds 3
}
if (-not $healthOk) { throw 'backend did not become healthy within the timeout' }
if (-not $dbOk) { throw 'AqsatDemo database was never created - check .logs/backend-demo.log' }
Write-Host 'Demo backend up: http://localhost:5027 (DB: AqsatDemo)'
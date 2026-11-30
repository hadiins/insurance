#Requires -Version 5.1
<#
.SYNOPSIS
  Run the unit/endpoint test suite with a project-local, writable TMP/TEMP.
.DESCRIPTION
  Two environment problems used to make suite runs depend on the machine: ClosedXML writes .tmp
  files under the OS temp directory (which is not always writable for the test host), and the
  suite needs a real SQL Server with Row-Level Security. This script pins both per run:

    TMP/TEMP               -> <repo>/.tmp-test  (gitignored, recreated each run)
    AQSAT_TEST_CONNECTION  -> -Connection, or the current environment variable

  All extra arguments after the named parameters are forwarded to `dotnet test`
  (for example --filter, --logger, --no-build).
.EXAMPLE
  $env:AQSAT_TEST_CONNECTION = 'Server=localhost;Database=AqsatTest;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=true'
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts/test.ps1
.EXAMPLE
  powershell -File scripts/test.ps1 -Filter "FullyQualifiedName~OwnerBootstrap"
#>
[CmdletBinding()]
param(
  [string]$Connection,
  [string]$Filter,
  [switch]$NoBuild,
  [switch]$Release,
  [Parameter(ValueFromRemainingArguments = $true)]
  [string[]]$Rest
)

$ErrorActionPreference = 'Stop'
$RootDir = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)

if (-not $Connection) { $Connection = $env:AQSAT_TEST_CONNECTION }
if (-not $Connection) {
  throw 'Set AQSAT_TEST_CONNECTION or pass -Connection; the suite never guesses a database.'
}

# ClosedXML (xlsx export/import tests) writes temp files through TMP/TEMP; point them at a
# folder this process definitely owns instead of relying on the machine's AppData ACLs.
$env:AQSAT_TEST_CONNECTION = $Connection
$env:TMP = Join-Path $RootDir '.tmp-test'
$env:TEMP = $env:TMP
if (Test-Path $env:TMP) { Remove-Item -Recurse -Force $env:TMP -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Force -Path $env:TMP | Out-Null

$dotnetArgs = @(
  'test', (Join-Path $RootDir 'tests/Aqsat.UnitTests/Aqsat.UnitTests.csproj'),
  '--nologo'
)
if ($NoBuild) { $dotnetArgs += '--no-build' }
if ($Release) { $dotnetArgs += '--configuration', 'Release' }
if ($Filter) { $dotnetArgs += @('--filter', $Filter) }
if ($Rest) { $dotnetArgs += $Rest }

& dotnet @dotnetArgs
$exit = $LASTEXITCODE

Remove-Item -Recurse -Force $env:TMP -ErrorAction SilentlyContinue
exit $exit

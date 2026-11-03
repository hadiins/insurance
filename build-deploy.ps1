$ErrorActionPreference = 'Stop'
$root = 'D:\software\new app\.claude\worktrees\project-access-f2b3ec'
$work = 'C:\Users\Administrator\.cline\worktrees\97ef5\project-access-f2b3ec'
$log  = Join-Path $work 'build-log.txt'
Set-Content $log "build start $(Get-Date -Format o)" -Encoding utf8
function L($m) { Add-Content $log $m }

try {
    # 1) keep the previous publish dir as a reference (never delete)
    $pub = Join-Path $root 'publish-monsterasp'
    if (Test-Path $pub) {
        $prev = Join-Path $root ('publish-monsterasp-prev-' + (Get-Date -Format 'yyyyMMdd_HHmmss'))
        Rename-Item $pub $prev
        L "renamed old publish -> $prev"
    }

    # 2) frontend build
    Push-Location (Join-Path $root 'src\aqsat-web')
    if (-not (Test-Path 'node_modules')) { L 'npm ci...'; npm ci 2>&1 | Out-Null }
    L 'npm run build...'
    npm run build 2>&1 | ForEach-Object { L "npm: $_" }
    if ($LASTEXITCODE -ne 0) { throw "npm build failed (exit $LASTEXITCODE)" }
    Pop-Location

    # 3) version (single source of truth)
    $ver = (Get-Content (Join-Path $root 'src\aqsat-web\package.json') -Raw | ConvertFrom-Json).version
    L "version=$ver"

    # 4) backend publish, stamped with the same version
    $dargs = @('publish', (Join-Path $root 'src\Aqsat.Api\Aqsat.Api.csproj'),
              '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
              "-p:Version=$ver", "-p:InformationalVersion=$ver",
              '-o', $pub)
    L "dotnet $($dargs -join ' ')"
    & dotnet @dargs 2>&1 | ForEach-Object { L "dotnet: $_" }
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)" }

    # 5) frontend dist -> publish wwwroot (established deploy-ftp.ps1 pattern)
    $webroot = Join-Path $pub 'wwwroot'
    if (Test-Path $webroot) { Remove-Item $webroot -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $webroot | Out-Null
    Copy-Item -Path (Join-Path $root 'src\aqsat-web\dist\*') -Destination $webroot -Recurse -Force

    $count = (Get-ChildItem $pub -Recurse -File).Count
    L "publish files=$count"
    L "DONE-OK"
    exit 0
} catch {
    L "FATAL: $($_.Exception.Message)"
    exit 1
}

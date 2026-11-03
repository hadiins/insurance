# deploy-diff.ps1 — v1.9.0 deploy to monsterasp.net (site85775.siteasp.net).
#
# Upload plan (NON-DESTRUCTIVE — nothing on the server is ever deleted except
# our own app_offline.htm at the very end):
#   1. app_offline.htm first (IIS stops the worker so DLLs are released).
#   2. Every file in the new publish that is NEW or CHANGED vs the previous
#      publish (MD5 diff) — this covers first-party DLLs, changed third-party
#      assemblies, a changed Aqsat.Api.deps.json (Microsoft.ML closure), and
#      the whole SPA bundle. index.html is pushed to the END so the HTML never
#      references an asset that has not landed yet.
#   3. web.config is HARD-EXCLUDED (it holds the live connection string, JWT
#      key, encryption key and bootstrap secret on the server).
#   4. app_offline.htm removed -> site back online; EF applies the pending
#      WidenPlatePartsForMotorcycle migration on startup.
param(
    [string]$Root      = 'D:\software\new app\.claude\worktrees\project-access-f2b3ec',
    [string]$LocalRoot = '',
    [string]$FtpHost   = 'site85775.siteasp.net',
    [string]$RemoteRoot= 'wwwroot',
    [string]$User      = 'site85775',
    [string]$Pass      = 'mJ!8Z6k=-C2i',
    [int]$Rounds       = 6,
    [int]$DelaySeconds = 10
)
$ErrorActionPreference = 'Stop'
if (-not $LocalRoot) { $LocalRoot = Join-Path $Root 'publish-monsterasp' }
$work = 'C:\Users\Administrator\.cline\worktrees\97ef5\project-access-f2b3ec'
$log  = Join-Path $work 'deploy-log.txt'
Set-Content $log "deploy start $(Get-Date -Format o)" -Encoding utf8
function L($m) { Add-Content $log $m }

$cred = New-Object System.Net.NetworkCredential($User, $Pass)

function New-FtpReq([string]$uri, [string]$method) {
    $r = [System.Net.FtpWebRequest]::Create($uri)
    $r.Credentials = $cred
    $r.Proxy = $null
    $r.Method = $method
    $r.UseBinary = $true
    $r.UsePassive = $true
    $r.Timeout = 120000
    $r.ReadWriteTimeout = 120000
    return $r
}

function Send-File([string]$local, [string]$remote) {
    $uri = "ftp://$FtpHost/$remote"
    $bytes = [System.IO.File]::ReadAllBytes($local)
    for ($a = 1; $a -le 4; $a++) {
        try {
            $req = New-FtpReq $uri ([System.Net.WebRequestMethods+Ftp]::UploadFile)
            $req.ContentLength = $bytes.Length
            $st = $req.GetRequestStream()
            $st.Write($bytes, 0, $bytes.Length)
            $st.Close()
            $resp = $req.GetResponse(); $resp.Close()
            $v = New-FtpReq $uri ([System.Net.WebRequestMethods+Ftp]::GetFileSize)
            $vr = $v.GetResponse(); $sz = $vr.ContentLength; $vr.Close()
            if ($sz -ne $bytes.Length) { throw "size mismatch remote=$sz local=$($bytes.Length)" }
            return
        } catch {
            if ($a -eq 4) { throw }
            Start-Sleep -Seconds 3
        }
    }
}

function Delete-Remote([string]$remote) {
    try {
        $d = New-FtpReq "ftp://$FtpHost/$remote" ([System.Net.WebRequestMethods+Ftp]::DeleteFile)
        $d.GetResponse().Close() | Out-Null
        return $true
    } catch { return $false }
}

# --- previous publish (reference for the diff; kept on disk, never deleted) ---
$prevRoot = $null
$prevDirs = Get-ChildItem $Root -Directory -Filter 'publish-monsterasp-prev-*' -ErrorAction SilentlyContinue | Sort-Object Name
if ($prevDirs) { $prevRoot = $prevDirs[-1].FullName }
L "local = $LocalRoot"
L "prev  = $prevRoot"

$alwaysRoot = @(
    'Aqsat.Api.dll', 'Aqsat.Api.pdb', 'Aqsat.Api.runtimeconfig.json',
    'Aqsat.Application.dll', 'Aqsat.Application.pdb',
    'Aqsat.Domain.dll', 'Aqsat.Domain.pdb',
    'Aqsat.Infrastructure.dll', 'Aqsat.Infrastructure.pdb',
    'appsettings.json'
)
$exclude = @('web.config', 'appsettings.Development.json')

# --- build the diff upload plan ---
$plan = New-Object System.Collections.Generic.List[object]
$allNew = Get-ChildItem $LocalRoot -Recurse -File
$newMap = @{}
foreach ($f in $allNew) { $newMap[$f.FullName.Substring($LocalRoot.Length + 1).Replace('\', '/')] = $f }

$changed = 0; $added = 0; $same = 0
foreach ($kv in $newMap.GetEnumerator()) {
    $rel = $kv.Key
    if ($exclude -contains (Split-Path $rel -Leaf)) { L "SKIP(excluded) $rel"; continue }
    $need = $true
    if ($rel -like 'wwwroot/*') { $need = $true }   # SPA always re-shipped (hashed assets) — but index.html goes last
    elseif ($prevRoot) {
        $p = Join-Path $prevRoot ($rel.Replace('/', '\'))
        if (Test-Path -LiteralPath $p) {
            $h1 = (Get-FileHash -LiteralPath $kv.Value.FullName -Algorithm MD5).Hash
            $h2 = (Get-FileHash -LiteralPath $p -Algorithm MD5).Hash
            if ($h1 -eq $h2) { $need = $false; $same++ } else { $changed++ }
        } else { $added++ }
    }
    if ($need) { $plan.Add($kv.Value) }
}
foreach ($r in $alwaysRoot) {
    if (-not ($plan | Where-Object { $_.FullName.Substring($LocalRoot.Length + 1).Replace('\', '/') -eq $r })) {
        $fp = Join-Path $LocalRoot $r
        if (Test-Path -LiteralPath $fp) {
            if ($prevRoot -and (Test-Path -LiteralPath (Join-Path $prevRoot $r))) {
                $h1 = (Get-FileHash -LiteralPath $fp -Algorithm MD5).Hash
                $h2 = (Get-FileHash -LiteralPath (Join-Path $prevRoot $r) -Algorithm MD5).Hash
                if ($h1 -eq $h2) { continue }
            }
            $plan.Add((Get-Item -LiteralPath $fp))
        }
    }
}

# ordering: everything first, index.html absolutely last
$ordered = @($plan | Where-Object { $_.Name -ne 'index.html' }) + @($plan | Where-Object { $_.Name -eq 'index.html' })
$bytesTotal = ($ordered | Measure-Object -Property Length -Sum).Sum
L "plan: $($ordered.Count) files ($changed changed, $added new, $same identical-skipped), $([math]::Round($bytesTotal/1MB,1)) MB"

# --- step 1: take the site offline ---
$offlineLocal = Join-Path $work 'app_offline.htm'
Set-Content $offlineLocal '<html><body><h3>Updating — back shortly.</h3></body></html>' -Encoding ASCII
Send-File $offlineLocal "$RemoteRoot/app_offline.htm"
L "app_offline.htm uploaded - waiting $DelaySeconds s..."
Start-Sleep -Seconds $DelaySeconds

# --- step 2: upload the diff with retry rounds ---
$remaining = $ordered
for ($round = 1; $round -le $Rounds -and $remaining.Count -gt 0; $round++) {
    L "=== Round ${round}: $($remaining.Count) files remaining ==="
    $failed = @()
    foreach ($f in $remaining) {
        $rel = $f.FullName.Substring($LocalRoot.Length + 1).Replace('\', '/')
        try {
            Send-File $f.FullName "$RemoteRoot/$rel"
            L "  ok: $rel"
        } catch {
            L "  FAILED: $rel -> $($_.Exception.Message)"
            $failed += $f
        }
    }
    $remaining = $failed
    if ($remaining.Count -gt 0 -and $round -lt $Rounds) {
        L "Round $round done, $($remaining.Count) failing. Waiting $DelaySeconds s..."
        Start-Sleep -Seconds $DelaySeconds
    }
}

L "FINAL: $($ordered.Count - $remaining.Count)/$($ordered.Count) uploaded."
if ($remaining.Count -gt 0) {
    $remaining | ForEach-Object { L "STILL FAILED: $($_.FullName.Substring($LocalRoot.Length + 1))" }
    L "app_offline.htm LEFT IN PLACE - site stays offline until a successful re-run."
    exit 1
}

# --- step 3: back online ---
if (Delete-Remote "$RemoteRoot/app_offline.htm") {
    L "app_offline.htm removed - site is back online."
    L "DONE-OK"
    exit 0
} else {
    L "WARNING: could not remove app_offline.htm over FTP."
    exit 2
}

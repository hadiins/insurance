# Fix-deploy #2: upload every root file that is missing or size-different on the server
# (picks up the Microsoft.ML.* assemblies Phase 2B added, the refreshed Aqsat.Api.deps.json,
# and any other changed lib), plus the PD model + sidecar, then bounce via app_offline.htm.
$ErrorActionPreference = 'Stop'
$LocalRoot = 'D:\software\new app\.claude\worktrees\project-access-f2b3ec\publish-monsterasp'
$ModelRoot = 'D:\software\new app\.claude\worktrees\project-access-f2b3ec\artifacts\pd-model'
$FtpHost = 'site85775.siteasp.net'; $User = 'site85775'; $Pass = 'mJ!8Z6k=-C2i'; $RemoteRoot = 'wwwroot'
$cred = New-Object System.Net.NetworkCredential($User, $Pass)
$out = 'D:\software\new app\.claude\worktrees\project-access-f2b3ec\fix-run.log'
Set-Content $out "start $(Get-Date -Format o)" -Encoding utf8

function Ftp-Req([string]$uri, [string]$method) {
    $r = [System.Net.FtpWebRequest]::Create($uri)
    $r.Credentials = $cred; $r.Proxy = $null; $r.Method = $method
    $r.UseBinary = $true; $r.UsePassive = $true; $r.Timeout = 120000
    $r.ReadWriteTimeout = 120000
    return $r
}
function Send-File([string]$local, [string]$remote) {
    $uri = "ftp://$FtpHost/$remote"
    $bytes = [System.IO.File]::ReadAllBytes($local)
    for ($a = 1; $a -le 4; $a++) {
        try {
            $req = Ftp-Req $uri ([System.Net.WebRequestMethods+Ftp]::UploadFile)
            $req.ContentLength = $bytes.Length
            $st = $req.GetRequestStream(); $st.Write($bytes, 0, $bytes.Length); $st.Close()
            $resp = $req.GetResponse(); $resp.Close()
            $v = Ftp-Req $uri ([System.Net.WebRequestMethods+Ftp]::GetFileSize)
            $vr = $v.GetResponse(); $sz = $vr.ContentLength; $vr.Close()
            if ($sz -ne $bytes.Length) { throw "size mismatch remote=$sz local=$($bytes.Length)" }
            return
        } catch { if ($a -eq 4) { throw }; Start-Sleep -Seconds 3 }
    }
}
function Get-RemoteSizes {
    $req = Ftp-Req "ftp://$FtpHost/$RemoteRoot/" ([System.Net.WebRequestMethods+Ftp]::ListDirectoryDetails)
    $resp = $req.GetResponse(); $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
    $lines = $sr.ReadToEnd() -split "`n"; $sr.Close(); $resp.Close()
    $map = @{}
    foreach ($l in $lines) {
        $l = $l.Trim(); if (-not $l) { continue }
        if ($l -match '^[-d][rwx\-]{9}\s+\d+\s+\S+\s+\S+\s+(\d+)\s+\S+\s+\S+\s+\S+\s+(.+)$') {
            $name = $Matches[2].Trim()
            if ($l[0] -ne 'd') { $map[$name] = [long]$Matches[1] }
        }
    }
    return $map
}

$remote = Get-RemoteSizes
Add-Content $out "remote root files: $($remote.Count)"

$exclude = @('web.config', 'app_offline.htm', 'appsettings.Development.json')
$local = Get-ChildItem $LocalRoot -File | Where-Object {
    $_.Extension -in @('.dll', '.pdb', '.json', '.exe') -and $exclude -notcontains $_.Name
}
$plan = @()
foreach ($f in $local) {
    $rs = $remote[$f.Name]
    if ($null -eq $rs -or $rs -ne $f.Length) {
        $plan += [pscustomobject]@{ Local = $f.FullName; Name = $f.Name; LocalSize = $f.Length; RemoteSize = $rs }
    }
}
# model files (expected at wwwroot root; absent remotely)
foreach ($m in @('pd-model.zip', 'pd-model.sidecar.json')) {
    $p = Join-Path $ModelRoot $m
    $rs = $remote[$m]
    if (Test-Path -LiteralPath $p) {
        $len = (Get-Item -LiteralPath $p).Length
        if ($null -eq $rs -or $rs -ne $len) {
            $plan += [pscustomobject]@{ Local = $p; Name = $m; LocalSize = $len; RemoteSize = $rs }
        }
    } else { Add-Content $out "WARN missing local model file: $p" }
}

Add-Content $out "UPLOAD PLAN: $($plan.Count) files"
$plan | ForEach-Object { Add-Content $out ("  {0}  local={1} remote={2}" -f $_.Name, $_.LocalSize, $_.RemoteSize) }

$failed = @()
foreach ($i in $plan) {
    try { Send-File $i.Local "$RemoteRoot/$($i.Name)"; Add-Content $out "ok: $($i.Name)" }
    catch { Add-Content $out "FAILED: $($i.Name) -> $($_.Exception.Message)"; $failed += $i.Name }
}
Add-Content $out "UPLOAD_DONE failed=$($failed.Count)"

# bounce so the worker restarts with the new assemblies
try {
    Send-File (Join-Path $LocalRoot 'app_offline.htm') "$RemoteRoot/app_offline.htm"
    Add-Content $out "app_offline uploaded; sleeping 10s"
    Start-Sleep -Seconds 10
    $d = Ftp-Req "ftp://$FtpHost/$RemoteRoot/app_offline.htm" ([System.Net.WebRequestMethods+Ftp]::DeleteFile)
    $d.GetResponse().Close() | Out-Null
    Add-Content $out "app_offline removed - site back online"
} catch { Add-Content $out "BOUNCE_ERR: $($_.Exception.Message)" }
Add-Content $out "done $(Get-Date -Format o)"

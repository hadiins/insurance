# Enable ANCM stdout logging (byte-faithful edit of the live web.config), probe, fetch stdout logs.
$ErrorActionPreference = 'Continue'
$FtpHost = 'site85775.siteasp.net'; $User = 'site85775'; $Pass = 'mJ!8Z6k=-C2i'
$cred = New-Object System.Net.NetworkCredential($User, $Pass)
$outDir = 'D:\software\new app\.claude\worktrees\project-access-f2b3ec'
$out = Join-Path $outDir 'stdout-diag.txt'
Set-Content $out "start $(Get-Date -Format o)" -Encoding utf8

function Ftp-Req([string]$uri, [string]$method) {
    $r = [System.Net.FtpWebRequest]::Create($uri)
    $r.Credentials = $cred; $r.Proxy = $null; $r.Method = $method
    $r.UseBinary = $true; $r.UsePassive = $true; $r.Timeout = 60000
    $r.ReadWriteTimeout = 60000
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
            $resp = $req.GetResponse(); $resp.Close(); return
        } catch { if ($a -eq 4) { throw }; Start-Sleep -Seconds 3 }
    }
}

# 1) enable stdout log in a copy of the LIVE config (we downloaded it earlier)
$wc = Join-Path $outDir 'server-web.config'
$lines = [System.IO.File]::ReadAllText($wc)
$enabled = $lines -replace 'stdoutLogEnabled="false"', 'stdoutLogEnabled="true"'
if ($enabled -eq $lines) { Add-Content $out "WARN: pattern not found - already enabled or content changed" }
$tmp = Join-Path $outDir 'web.config.stdout'
[System.IO.File]::WriteAllText($tmp, $enabled)
try { Send-File $tmp 'wwwroot/web.config'; Add-Content $out "web.config(stdout=true) uploaded" }
catch { Add-Content $out "UPLOAD_ERR=$($_.Exception.Message)"; exit }

# 2) probe twice to trigger worker attempts
Start-Sleep -Seconds 3
foreach ($u in @('http://ins2.runasp.net/', 'http://ins2.runasp.net/api/health', 'http://ins2.runasp.net/')) {
    try { $r = Invoke-WebRequest $u -UseBasicParsing -TimeoutSec 30; Add-Content $out "HTTP $u => $($r.StatusCode)" }
    catch { $c = 0; if ($_.Exception.Response) { $c = [int]$_.Exception.Response.StatusCode }; Add-Content $out "HTTP $u => $c $($_.Exception.Message)" }
    Start-Sleep -Seconds 2
}

# 3) list logs dir for stdout files
try {
    $req = Ftp-Req "ftp://$FtpHost/wwwroot/logs/" ([System.Net.WebRequestMethods+Ftp]::ListDirectoryDetails)
    $resp = $req.GetResponse(); $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
    $details = $sr.ReadToEnd(); $sr.Close(); $resp.Close()
    Add-Content $out "LOGS_LISTING:"
    ($details -split "`n") | Where-Object { $_ -match 'stdout' } | ForEach-Object { Add-Content $out "  $($_.Trim())" }
    # also newest regular log line
    ($details -split "`n") | Where-Object { $_ -match 'aqsat-api-20261012' } | Sort-Object | Select-Object -Last 3 | ForEach-Object { Add-Content $out "  $($_.Trim())" }
} catch { Add-Content $out "LIST_ERR=$($_.Exception.Message)" }

# 4) download any stdout files
foreach ($m in ([regex]::Matches($details, 'stdout[^\s]*'))) {
    $fn = $m.Value
    try {
        $d = Ftp-Req "ftp://$FtpHost/wwwroot/logs/$fn" ([System.Net.WebRequestMethods+Ftp]::DownloadFile)
        $r2 = $d.GetResponse(); $rs = $r2.GetResponseStream()
        $fs = [System.IO.File]::Create((Join-Path $outDir "srv-stdout-$fn"))
        $rs.CopyTo($fs); $fs.Close(); $rs.Close(); $r2.Close()
        Add-Content $out "DL=$fn"
    } catch { Add-Content $out "DL_ERR[$fn]=$($_.Exception.Message)" }
}
Add-Content $out "done $(Get-Date -Format o)"

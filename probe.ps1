# Probe: HTTP error body + logs dir listing (read-only).
$ErrorActionPreference = 'Continue'
$FtpHost = 'site85775.siteasp.net'; $User = 'site85775'; $Pass = 'mJ!8Z6k=-C2i'
$cred = New-Object System.Net.NetworkCredential($User, $Pass)
$outDir = 'D:\software\new app\.claude\worktrees\project-access-f2b3ec'
$out = Join-Path $outDir 'probe-http.txt'
Set-Content $out "start $(Get-Date -Format o)" -Encoding utf8

function Ftp-Req([string]$uri, [string]$method) {
    $r = [System.Net.FtpWebRequest]::Create($uri)
    $r.Credentials = $cred; $r.Proxy = $null; $r.Method = $method
    $r.UseBinary = $true; $r.UsePassive = $true; $r.Timeout = 60000
    return $r
}

# 1) HTTP GET /
try {
    $r = Invoke-WebRequest 'http://ins2.runasp.net/' -UseBasicParsing -TimeoutSec 30
    Add-Content $out "GET_/_STATUS=$($r.StatusCode)"
    Add-Content $out "GET_/_BODY_HEAD:"
    Add-Content $out ($r.Content.Substring(0, [Math]::Min(1500, $r.Content.Length)))
} catch {
    Add-Content $out "GET_/_EX=$($_.Exception.Message)"
    if ($_.Exception.Response) {
        try {
            $sr = New-Object System.IO.StreamReader($_.Exception.Response.GetResponseStream())
            $body = $sr.ReadToEnd(); $sr.Close()
            Add-Content $out "GET_/_BODY:"
            Add-Content $out ($body.Substring(0, [Math]::Min(2500, $body.Length)))
        } catch { Add-Content $out "BODY_ERR=$($_.Exception.Message)" }
    }
}

# 2) HTTP GET /api/health
try {
    $r2 = Invoke-WebRequest 'http://ins2.runasp.net/api/health' -UseBasicParsing -TimeoutSec 30
    Add-Content $out "HEALTH_STATUS=$($r2.StatusCode)"
    Add-Content $out ($r2.Content.Substring(0, [Math]::Min(500, $r2.Content.Length)))
} catch {
    Add-Content $out "HEALTH_EX=$($_.Exception.Message)"
    if ($_.Exception.Response) { Add-Content $out "HEALTH_CODE=$([int]$_.Exception.Response.StatusCode)" }
}

# 3) LIST wwwroot/logs
try {
    $req = Ftp-Req "ftp://$FtpHost/wwwroot/logs/" ([System.Net.WebRequestMethods+Ftp]::ListDirectory)
    $resp = $req.GetResponse(); $sr2 = New-Object System.IO.StreamReader($resp.GetResponseStream())
    $names = $sr2.ReadToEnd() -split "`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ }
    $sr2.Close(); $resp.Close()
    Add-Content $out "LOGS_DIR:"
    $names | ForEach-Object { Add-Content $out "  $_" }
} catch { Add-Content $out "LOGS_LIST_ERR=$($_.Exception.Message)" }

# 4) detail listing of wwwroot root (sizes/timestamps for key files)
try {
    $req2 = Ftp-Req "ftp://$FtpHost/wwwroot/" ([System.Net.WebRequestMethods+Ftp]::ListDirectoryDetails)
    $resp2 = $req2.GetResponse(); $sr3 = New-Object System.IO.StreamReader($resp2.GetResponseStream())
    $details = $sr3.ReadToEnd() -split "`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ }
    $sr3.Close(); $resp2.Close()
    Add-Content $out "ROOT_DETAILS_KEY:"
    $details | Where-Object { $_ -match 'Aqsat\.|deps\.json|runtimeconfig|web\.config|app_offline|Microsoft\.ML' } | ForEach-Object { Add-Content $out "  $_" }
} catch { Add-Content $out "DETAILS_ERR=$($_.Exception.Message)" }

Add-Content $out "done $(Get-Date -Format o)"

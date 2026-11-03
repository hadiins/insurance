# Revert ANCM stdout logging to false (keep live env vars from server-web.config).
$ErrorActionPreference = 'Stop'
$FtpHost = 'site85775.siteasp.net'; $User = 'site85775'; $Pass = 'mJ!8Z6k=-C2i'
$cred = New-Object System.Net.NetworkCredential($User, $Pass)
$outDir = 'D:\software\new app\.claude\worktrees\project-access-f2b3ec'
$out = Join-Path $outDir 'revert-stdout.txt'
Set-Content $out "start $(Get-Date -Format o)" -Encoding utf8
function Ftp-Req([string]$uri, [string]$method) {
    $r = [System.Net.FtpWebRequest]::Create($uri)
    $r.Credentials = $cred; $r.Proxy = $null; $r.Method = $method
    $r.UseBinary = $true; $r.UsePassive = $true; $r.Timeout = 60000
    $r.ReadWriteTimeout = 60000
    return $r
}
$wc = Join-Path $outDir 'server-web.config'
$txt = [System.IO.File]::ReadAllText($wc)
if ($txt -notmatch 'stdoutLogEnabled="false"') { Add-Content $out "WARN: server-web.config not false?!"; }
else { Add-Content $out "local server-web.config already stdout=false OK" }
$bytes = [System.IO.File]::ReadAllBytes($wc)
$uri = "ftp://$FtpHost/wwwroot/web.config"
for ($a=1; $a -le 4; $a++) {
  try {
    $req = Ftp-Req $uri ([System.Net.WebRequestMethods+Ftp]::UploadFile)
    $req.ContentLength = $bytes.Length
    $st = $req.GetRequestStream(); $st.Write($bytes,0,$bytes.Length); $st.Close()
    $resp = $req.GetResponse(); $resp.Close()
    Add-Content $out "web.config(stdout=false) uploaded attempt=$a"
    break
  } catch { Add-Content $out "UPLOAD_TRY${a}_ERR=$($_.Exception.Message)"; if ($a -eq 4) { throw }; Start-Sleep -Seconds 3 }
}
Start-Sleep -Seconds 8
foreach ($u in @('http://ins2.runasp.net/', 'http://ins2.runasp.net/api/health')) {
  try { $r = Invoke-WebRequest $u -UseBasicParsing -TimeoutSec 30; Add-Content $out "HTTP $u => $($r.StatusCode) len=$($r.RawContentLength)" }
  catch { $c=0; if ($_.Exception.Response) { $c=[int]$_.Exception.Response.StatusCode }; Add-Content $out "HTTP $u => $c $($_.Exception.Message)" }
  Start-Sleep -Seconds 2
}
Add-Content $out "done $(Get-Date -Format o)"

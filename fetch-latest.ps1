# Download the newest server logs (read-only).
$ErrorActionPreference = 'Continue'
$FtpHost = 'site85775.siteasp.net'; $User = 'site85775'; $Pass = 'mJ!8Z6k=-C2i'
$cred = New-Object System.Net.NetworkCredential($User, $Pass)
$outDir = 'D:\software\new app\.claude\worktrees\project-access-f2b3ec'
$out = Join-Path $outDir 'fetch-latest.txt'
Set-Content $out "start $(Get-Date -Format o)" -Encoding utf8

function Ftp-Req([string]$uri, [string]$method) {
    $r = [System.Net.FtpWebRequest]::Create($uri)
    $r.Credentials = $cred; $r.Proxy = $null; $r.Method = $method
    $r.UseBinary = $true; $r.UsePassive = $true; $r.Timeout = 60000
    return $r
}

foreach ($f in @('aqsat-api-20261012_011.log','aqsat-api-20261012_010.log','aqsat-api-20261012_009.log')) {
    try {
        $d = Ftp-Req "ftp://$FtpHost/wwwroot/logs/$f" ([System.Net.WebRequestMethods+Ftp]::DownloadFile)
        $r2 = $d.GetResponse(); $rs = $r2.GetResponseStream()
        $fs = [System.IO.File]::Create((Join-Path $outDir "srv-$f"))
        $rs.CopyTo($fs); $fs.Close(); $rs.Close(); $r2.Close()
        Add-Content $out "OK=$f"
    } catch { Add-Content $out "ERR[$f]=$($_.Exception.Message)" }
}
Add-Content $out "done $(Get-Date -Format o)"

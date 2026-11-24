# List logs dir with sizes/timestamps; download the most recently modified log.
$ErrorActionPreference = 'Continue'
$FtpHost = 'site85775.siteasp.net'; $User = 'site85775'; $Pass = 'mJ!8Z6k=-C2i'
$cred = New-Object System.Net.NetworkCredential($User, $Pass)
$outDir = 'D:\software\new app\.claude\worktrees\project-access-f2b3ec'
$out = Join-Path $outDir 'logs-scan.txt'
Set-Content $out "start $(Get-Date -Format o)" -Encoding utf8

function Ftp-Req([string]$uri, [string]$method) {
    $r = [System.Net.FtpWebRequest]::Create($uri)
    $r.Credentials = $cred; $r.Proxy = $null; $r.Method = $method
    $r.UseBinary = $true; $r.UsePassive = $true; $r.Timeout = 60000
    return $r
}

$req = Ftp-Req "ftp://$FtpHost/wwwroot/logs/" ([System.Net.WebRequestMethods+Ftp]::ListDirectoryDetails)
$resp = $req.GetResponse(); $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
$lines = $sr.ReadToEnd() -split "`n"; $sr.Close(); $resp.Close()
$rows = @()
foreach ($l in $lines) {
    $l = $l.Trim(); if (-not $l) { continue }
    if ($l -match '^[-d][rwx\-]{9}\s+\d+\s+\S+\s+\S+\s+(\d+)\s+(\S+\s+\S+\s+\S+)\s+(.+)$') {
        $rows += [pscustomobject]@{ Size = [long]$Matches[1]; When = $Matches[2]; Name = $Matches[3].Trim() }
    }
}
$rows | Sort-Object When -Descending | ForEach-Object { Add-Content $out ("{0}  size={1}  when={2}" -f $_.Name, $_.Size, $_.When) }

$newest = $rows | Sort-Object When -Descending | Select-Object -First 1
if ($newest) {
    Add-Content $out "NEWEST=$($newest.Name)"
    try {
        $d = Ftp-Req "ftp://$FtpHost/wwwroot/logs/$($newest.Name)" ([System.Net.WebRequestMethods+Ftp]::DownloadFile)
        $r2 = $d.GetResponse(); $rs = $r2.GetResponseStream()
        $fs = [System.IO.File]::Create((Join-Path $outDir 'srv-newest.log'))
        $rs.CopyTo($fs); $fs.Close(); $rs.Close(); $r2.Close()
        Add-Content $out "DOWNLOADED"
    } catch { Add-Content $out "DL_ERR=$($_.Exception.Message)" }
}
Add-Content $out "done $(Get-Date -Format o)"

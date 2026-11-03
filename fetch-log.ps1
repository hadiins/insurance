# Read-only diagnostics: list remote wwwroot + download today's API log.
$ErrorActionPreference = 'Continue'
$FtpHost = 'site85775.siteasp.net'; $User = 'site85775'; $Pass = 'mJ!8Z6k=-C2i'
$cred = New-Object System.Net.NetworkCredential($User, $Pass)
$outDir = 'D:\software\new app\.claude\worktrees\project-access-f2b3ec'
Set-Content -Path (Join-Path $outDir 'ftp-diag.txt') -Value "start $(Get-Date -Format o)" -Encoding utf8

function Ftp-Req([string]$uri, [string]$method) {
    $r = [System.Net.FtpWebRequest]::Create($uri)
    $r.Credentials = $cred; $r.Proxy = $null; $r.Method = $method
    $r.UseBinary = $true; $r.UsePassive = $true; $r.Timeout = 60000
    return $r
}

try {
    # 1) directory listing
    $req = Ftp-Req "ftp://$FtpHost/wwwroot/" ([System.Net.WebRequestMethods+Ftp]::ListDirectory)
    $resp = $req.GetResponse(); $sr = New-Object System.IO.StreamReader($resp.GetResponseStream())
    $names = $sr.ReadToEnd() -split "`n" | ForEach-Object { $_.Trim() } | Where-Object { $_ }
    $sr.Close(); $resp.Close()
    Add-Content (Join-Path $outDir 'ftp-diag.txt') "LIST_COUNT=$($names.Count)"
    $names | Set-Content (Join-Path $outDir 'server-root-files.txt') -Encoding utf8
    # key presence checks
    foreach ($probe in @('Microsoft.ML.Data.dll','Microsoft.ML.Core.dll','Microsoft.ML.Transforms.dll','Microsoft.ML.Primitives.dll','Aqsat.Api.deps.json','pd-model.zip','appsettings.Production.json','logs')) {
        $hit = $names -contains $probe
        Add-Content (Join-Path $outDir 'ftp-diag.txt') "HAS_$probe=$hit"
    }
} catch { Add-Content (Join-Path $outDir 'ftp-diag.txt') "LIST_ERR: $($_.Exception.Message)" }

# 2) download today's log (and yesterday's if present)
foreach ($day in @('20261012','20261011')) {
    try {
        $d = Ftp-Req "ftp://$FtpHost/wwwroot/logs/aqsat-api-$day.log" ([System.Net.WebRequestMethods+Ftp]::DownloadFile)
        $r2 = $d.GetResponse()
        $rs = $r2.GetResponseStream()
        $fs = [System.IO.File]::Create((Join-Path $outDir "server-api-$day.log"))
        $rs.CopyTo($fs); $fs.Close(); $rs.Close(); $r2.Close()
        Add-Content (Join-Path $outDir 'ftp-diag.txt') "LOG_DOWNLOADED=$day"
    } catch { Add-Content (Join-Path $outDir 'ftp-diag.txt') "LOG_ERR[$day]: $($_.Exception.Message)" }
}
Add-Content (Join-Path $outDir 'ftp-diag.txt') "done $(Get-Date -Format o)"

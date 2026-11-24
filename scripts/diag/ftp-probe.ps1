# ftp-probe.ps1 — read-only. Probes candidate paths for the live app's marker files.
$host_ = "site85775.siteasp.net"
$user  = "site85775"
$pass  = "mJ!8Z6k=-C2i"

function Get-FileSize($uri) {
    $req = [System.Net.FtpWebRequest]::Create($uri)
    $req.Method = [System.Net.WebRequestMethods+Ftp]::GetFileSize
    $req.Credentials = New-Object System.Net.NetworkCredential($user, $pass)
    $req.UseBinary = $true
    $req.UsePassive = $true
    try { $resp = $req.GetResponse(); $len = $resp.ContentLength; $resp.Close(); return "OK ($len bytes)" }
    catch { return "ERR $($_.Exception.Response.StatusDescription)" }
}

function List-Ftp($uri) {
    $req = [System.Net.FtpWebRequest]::Create($uri)
    $req.Method = [System.Net.WebRequestMethods+Ftp]::ListDirectoryDetails
    $req.Credentials = New-Object System.Net.NetworkCredential($user, $pass)
    $req.UseBinary = $true
    $req.UsePassive = $true
    try {
        $resp = $req.GetResponse()
        $reader = New-Object System.IO.StreamReader($resp.GetResponseStream())
        $out = $reader.ReadToEnd()
        $reader.Close(); $resp.Close()
        return ($out -split "`r?`n" | Where-Object { $_ -match '<DIR>|^\d|^d' -and $_ -notmatch '<|>|font|color' })
    } catch { return @("ERR: $($_.Exception.Message)") }
}

Write-Output "===== bare host listing (home dir) ====="
(List-Ftp "ftp://$host_") | ForEach-Object { Write-Output "  $_" }

Write-Output ""
Write-Output "===== probing web.config / Aqsat.Api.dll at candidate paths ====="
$candidates = @(
    "/web.config","/Aqsat.Api.dll",
    "/wwwroot/web.config","/wwwroot/Aqsat.Api.dll",
    "/site/wwwroot/web.config","/site/wwwroot/Aqsat.Api.dll",
    "/site85775.siteasp.net/wwwroot/web.config",
    "/wwwroot/wwwroot/web.config","/wwwroot/wwwroot/Aqsat.Api.dll"
)
foreach ($c in $candidates) {
    $r = Get-FileSize "ftp://$host_$c"
    Write-Output ("  {0,-45} {1}" -f $c, $r)
}

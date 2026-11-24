# ftp-explore.ps1 — read-only. Finds where the live app (web.config / Aqsat.Api.dll) currently lives.
$host_ = "site85775.siteasp.net"
$user  = "site85775"
$pass  = "mJ!8Z6k=-C2i"

function List-Ftp($uri) {
    $req = [System.Net.FtpWebRequest]::Create($uri)
    $req.Method = [System.Net.WebRequestMethods+Ftp]::ListDirectory
    $req.Credentials = New-Object System.Net.NetworkCredential($user, $pass)
    $req.UseBinary = $true
    $req.UsePassive = $true
    try {
        $resp = $req.GetResponse()
        $reader = New-Object System.IO.StreamReader($resp.GetResponseStream())
        $out = $reader.ReadToEnd()
        $reader.Close(); $resp.Close()
        return ($out -split "`r?`n" | Where-Object { $_ -ne "" })
    } catch {
        return @("ERROR: $($_.Exception.Message)")
    }
}

foreach ($p in @("/", ".", "/wwwroot", "/site/wwwroot", "/wwwroot/wwwroot", "/site", "/httpdocs")) {
    Write-Output "===== $p ====="
    $items = List-Ftp "ftp://$host_$p"
    # Only show entries that look like real names (skip HTML noise)
    $items | Where-Object { $_ -notmatch '<|>|\{|\}|font-|color:|padding|margin|display' } | Select-Object -First 60 | ForEach-Object { Write-Output "  $_" }
}

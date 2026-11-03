# ftp-list.ps1 — read-only FTP directory listing to inspect the server layout.
param([string]$Path = "/wwwroot")

$host_ = "site85775.siteasp.net"
$user  = "site85775"
$pass  = "mJ!8Z6k=-C2i"

function List-Ftp($uri) {
    $req = [System.Net.FtpWebRequest]::Create($uri)
    $req.Method = [System.Net.WebRequestMethods+Ftp]::ListDirectoryDetails
    $req.Credentials = New-Object System.Net.NetworkCredential($user, $pass)
    $req.UseBinary = $true
    $resp = $req.GetResponse()
    $reader = New-Object System.IO.StreamReader($resp.GetResponseStream())
    $out = $reader.ReadToEnd()
    $reader.Close(); $resp.Close()
    return $out
}

Write-Output "===== LISTING $Path ====="
Write-Output (List-Ftp "ftp://$host_$Path")

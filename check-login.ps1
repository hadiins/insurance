Get-Content .\.logs\backend.log -Tail 60
Write-Output "=== health ==="
(Invoke-WebRequest -Uri http://localhost:5027/health -UseBasicParsing -TimeoutSec 10).StatusCode

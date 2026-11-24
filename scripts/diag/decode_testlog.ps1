$filePath = "d:\software\new app\.claude\worktrees\project-access-f2b3ec\test.log"
$bytes = [System.IO.File]::ReadAllBytes($filePath)
$text = [System.Text.Encoding]::BigEndianUnicode.GetString($bytes)
$lines = $text -split "\r?\n"

$summary = @()
foreach ($line in $lines) {
    if ($line -match "(Passed!|Failed!|Total!|Duration!|Starting!|Error!|DatabaseBackupJobTests)" -or $line -match "Fatal") {
        $summary += $line
    }
}

$summary | Select-Object -Last 40

# Decode test.log (UTF-16LE/BigEndianUnicode) and extract summary
$filePath = "d:\software\new app\.claude\worktrees\project-access-f2b3ec\test.log"
$bytes = [System.IO.File]::ReadAllBytes($filePath)
$text = [System.Text.Encoding]::BigEndianUnicode.GetString($bytes)
$lines = $text -split "`r`n"

# Extract key summary lines
$summary = @()
$matches = @{}

foreach ($line in $lines) {
    # Look for xunit summary lines
    if ($line -match "^\s*(?<test>\S+\.\w+)\s+(?<status>Passed|Failed|Ignored)!\s+(?<count>\d+),\s+(?<total>\d+)(?:\s+\((?<totalTime>[\d.]+s)\))?$") {
        $testName = $matches["test"]
        $status = $matches["status"]
        $count = [int]$matches["count"]
        $total = [int]$matches["total"]
        
        if (-not $summary.Contains($testName)) {
            $summary += "$testName: $status ($count/$total)"
        }
    }
    
    # Look for Overall summary
    if ($line -match "Overall\s+\((?<passed>\d+) passed,\s+(?<failed>\d+) failed,\s+(?<total>\d+) total,\s+(?<duration>[\d.]+s)\)") {
        $matches["passed"] = $matches["passed"].Trim()
        $matches["failed"] = $matches["failed"].Trim()
        $matches["total"] = $matches["total"].Trim()
        $matches["duration"] = $matches["duration"].Trim()
        $summary += "OVERALL: passed=$($matches["passed"]), failed=$($matches["failed"]), total=$($matches["total"]), duration=$($matches["duration"])"
    }
}

# Get last 30 lines
$summary | Select-Object -Last 30

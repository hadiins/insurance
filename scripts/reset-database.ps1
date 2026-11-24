$cs = 'Server=localhost;Database=master;User Id=sa;Password=4Q45BPLZyL8yOWdqCglj;TrustServerCertificate=True;MultipleActiveResultSets=true'
$c = New-Object System.Data.SqlClient.SqlConnection($cs)
$c.Open()

# Check if Aqsat exists
$cmd = $c.CreateCommand()
$cmd.CommandText = "SELECT COUNT(*) FROM sys.databases WHERE name = N'Aqsat'"
$count = [int]$cmd.ExecuteScalar()
Write-Host "Aqsat database exists: $count"

if ($count -gt 0) {
    # Kill all connections to Aqsat
    $cmd.CommandText = "ALTER DATABASE [Aqsat] SET SINGLE_USER WITH ROLLBACK IMMEDIATE"
    $cmd.ExecuteNonQuery()
    Write-Host "Set Aqsat to SINGLE_USER"

    # Drop database
    $cmd.CommandText = "DROP DATABASE [Aqsat]"
    $cmd.ExecuteNonQuery()
    Write-Host "Dropped Aqsat database"
}

# Create fresh database
$cmd.CommandText = "CREATE DATABASE [Aqsat]"
$cmd.ExecuteNonQuery()
Write-Host "Created fresh Aqsat database"

$c.Close()
Write-Host "Database reset complete."

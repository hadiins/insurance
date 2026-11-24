$connStr = "Server=localhost;Database=Aqsat;User Id=sa;Password=4Q45BPLZyL8yOWdqCglj;TrustServerCertificate=True"
$conn = New-Object System.Data.SqlClient.SqlConnection($connStr)
$conn.Open()
$cmd = $conn.CreateCommand()
$cmd.CommandText = "SELECT TOP 20 UserId, FullName, Mobile, Role, IsActive, IsDeleted FROM Users"
$reader = $cmd.ExecuteReader()
while ($reader.Read()) {
  $line = [string]::Format("{0} | {1} | {2} | {3} | active={4} del={5}", $reader["UserId"], $reader["FullName"], $reader["Mobile"], $reader["Role"], $reader["IsActive"], $reader["IsDeleted"])
  Write-Output $line
}
$reader.Close()
$cmd2 = $conn.CreateCommand()
$cmd2.CommandText = "SELECT COUNT(*) FROM Users WHERE IsDeleted=0"
$c = $cmd2.ExecuteScalar()
Write-Output ("TOTAL_ACTIVE_ROWS=" + $c)
$conn.Close()

$connStr = "Server=localhost;Database=Aqsat;User Id=sa;Password=4Q45BPLZyL8yOWdqCglj;TrustServerCertificate=True"
$conn = New-Object System.Data.SqlClient.SqlConnection($connStr)
$conn.Open()
$cmd = $conn.CreateCommand()
$cmd.CommandText = "SELECT TOP 20 FullName, Mobile, IsActive, IsDeleted FROM Users WHERE IsDeleted=0 ORDER BY BizId DESC"
$reader = $cmd.ExecuteReader()
while ($reader.Read()) {
  $line = [string]::Format("{0} | {1} | active={2} del={3}", $reader["FullName"], $reader["Mobile"], $reader["IsActive"], $reader["IsDeleted"])
  Write-Output $line
}
$reader.Close()
$conn.Close()

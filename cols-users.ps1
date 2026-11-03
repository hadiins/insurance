$connStr = "Server=localhost;Database=Aqsat;User Id=sa;Password=4Q45BPLZyL8yOWdqCglj;TrustServerCertificate=True"
$conn = New-Object System.Data.SqlClient.SqlConnection($connStr)
$conn.Open()
$cmd = $conn.CreateCommand()
$cmd.CommandText = "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME='Users' ORDER BY ORDINAL_POSITION"
$reader = $cmd.ExecuteReader()
while ($reader.Read()) { Write-Output $reader["COLUMN_NAME"] }
$reader.Close()
$conn.Close()

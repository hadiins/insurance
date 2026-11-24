$connStr = "Server=localhost;Database=Aqsat;User Id=sa;Password=4Q45BPLZyL8yOWdqCglj;TrustServerCertificate=True"
$conn = New-Object System.Data.SqlClient.SqlConnection($connStr)
$conn.Open()
function Q($sql) {
  $c = $conn.CreateCommand(); $c.CommandText = $sql
  $r = $c.ExecuteReader()
  while ($r.Read()) {
    $vals = @()
    for ($i = 0; $i -lt $r.FieldCount; $i++) { $vals += [string]$r.GetValue($i) }
    Write-Output ($vals -join " | ")
  }
  $r.Close()
}
Write-Output "--- Check attempted mobiles ---"
Q "SELECT FullName, Mobile, IsActive, IsDeleted, LEFT(PasswordHash,20) FROM Users WHERE Mobile IN (N'09127525640',N'09129990001',N'09121538456')"
Write-Output "--- Oldest 15 users (real?) ---"
Q "SELECT TOP 15 FullName, Mobile, IsActive, IsDeleted FROM Users WHERE IsDeleted=0 ORDER BY BizId ASC"
Write-Output "--- Orgs ---"
Q "SELECT TOP 20 Name, Code, Level, IsActive FROM Organizations WHERE IsDeleted=0 ORDER BY BizId ASC"
Write-Output "--- Demo DB users check ---"
$conn.ChangeDatabase("AqsatDemo")
Q "SELECT TOP 10 FullName, Mobile, IsActive FROM Users WHERE IsDeleted=0 ORDER BY BizId ASC"
Q "SELECT FullName, Mobile, IsActive, IsDeleted FROM Users WHERE Mobile IN (N'09127525640',N'09129990001',N'09121538456')"
$conn.Close()

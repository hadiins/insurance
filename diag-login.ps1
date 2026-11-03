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
Write-Output "--- Roles ---"
Q "SELECT TOP 30 Name FROM Roles WHERE IsDeleted=0 ORDER BY BizId"
Write-Output "--- Owner memberships ---"
Q "SELECT TOP 20 u.FullName, u.Mobile, u.IsActive AS uActive, r.Name AS role, o.Name AS org, o.IsActive AS oActive FROM UserOrgRoles m JOIN Users u ON u.Id=m.UserId JOIN Roles r ON r.Id=m.RoleId JOIN Organizations o ON o.Id=m.OrganizationId WHERE m.IsDeleted=0 AND r.Name LIKE N'%Owner%' ORDER BY u.BizId"
Write-Output "--- All memberships of first 10 users ---"
Q "SELECT TOP 30 u.FullName, u.Mobile, r.Name AS role, o.Name AS org, o.IsActive AS oActive FROM UserOrgRoles m JOIN Users u ON u.Id=m.UserId JOIN Roles r ON r.Id=m.RoleId LEFT JOIN Organizations o ON o.Id=m.OrganizationId WHERE m.IsDeleted=0 ORDER BY u.BizId DESC"
Write-Output "--- Recent SecurityEvents ---"
Q "SELECT TOP 15 Type, Severity, Mobile, Detail, OccurredAt FROM SecurityEvents WHERE IsDeleted=0 ORDER BY OccurredAt DESC"
$conn.Close()

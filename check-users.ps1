$cs = 'Server=localhost;Database=Aqsat;User Id=sa;Password=4Q45BPLZyL8yOWdqCglj;TrustServerCertificate=True;MultipleActiveResultSets=true'
$c = New-Object System.Data.SqlClient.SqlConnection($cs)
$c.Open()
$q = New-Object System.Data.SqlClient.SqlCommand("SELECT TOP 20 Mobile, FullName, IsActive, IsDeleted FROM dbo.Users ORDER BY BizId DESC", $c)
$r = $q.ExecuteReader()
while ($r.Read()) { Write-Output ("Mobile=" + $r['Mobile'] + " | Name=" + $r['FullName'] + " | Active=" + $r['IsActive'] + " | Deleted=" + $r['IsDeleted']) }
$r.Close()
$q2 = New-Object System.Data.SqlClient.SqlCommand("SELECT COUNT(*) FROM dbo.Users WHERE IsDeleted=0", $c)
Write-Output ("TOTAL_NOT_DELETED=" + $q2.ExecuteScalar())
$c.Close()

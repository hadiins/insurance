Add-Type -AssemblyName System.Data
$q = New-Object System.Data.SqlClient.SqlConnection($env:AQSAT_TEST_CONNECTION)
$q.Open()
$tx = $q.BeginTransaction()

function Exec([string]$sql, [hashtable]$params) {
    $c = $q.CreateCommand()
    $c.Transaction = $tx
    $c.CommandText = $sql
    if ($params) { foreach ($k in $params.Keys) { $p = $c.CreateParameter(); $p.ParameterName = $k; $p.Value = $params[$k]; [void]$c.Parameters.Add($p) } }
    $c.ExecuteNonQuery()
}
function Scalar([string]$sql, [hashtable]$params) {
    $c = $q.CreateCommand()
    $c.Transaction = $tx
    $c.CommandText = $sql
    if ($params) { foreach ($k in $params.Keys) { $p = $c.CreateParameter(); $p.ParameterName = $k; $p.Value = $params[$k]; [void]$c.Parameters.Add($p) } }
    $c.ExecuteScalar()
}

try {
    Exec 'ALTER SECURITY POLICY dbo.AgencyAccessPolicy WITH (STATE = OFF);'
    Write-Host 'RLS OFF'

    $orgsSql = @"
CREATE TABLE #orgs (Id UNIQUEIDENTIFIER PRIMARY KEY);
;WITH orgs AS (
    SELECT o.Id FROM Organizations o
    WHERE o.Level = @agencyLevel AND (o.AgencyCode = @code OR o.Code = @code)
    UNION ALL
    SELECT c.Id FROM Organizations c INNER JOIN orgs p ON c.ParentId = p.Id
)
INSERT INTO #orgs (Id) SELECT Id FROM orgs;
SELECT COUNT(*) FROM #orgs;
"@
    $n = Scalar $orgsSql @{ '@agencyLevel' = [byte]1; '@code' = '845552' }
    Write-Host "RESOLVE=$n"

    Write-Host ("OBJ_ORGS=" + [string](Scalar "SELECT OBJECT_ID('tempdb..#orgs');"))
    Exec 'CREATE TABLE #counts (Tbl NVARCHAR(258) NOT NULL, N INT NOT NULL);'
    Write-Host ("OBJ_ORGS2=" + [string](Scalar "SELECT OBJECT_ID('tempdb..#orgs');"))

    $agencySql = "SELECT QUOTENAME(SCHEMA_NAME(t.schema_id)) + N'.' + QUOTENAME(t.name) FROM sys.tables t WHERE EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = t.object_id AND c.name = N'AgencyId') ORDER BY t.name;"
    $c2 = $q.CreateCommand(); $c2.Transaction = $tx; $c2.CommandText = $agencySql
    $rdr = $c2.ExecuteReader()
    $tables = @()
    while ($rdr.Read()) { $tables += $rdr.GetString(0) }
    $rdr.Close()
    Write-Host ("AGENCY_TABLES=" + $tables.Count)

    $sb = New-Object System.Text.StringBuilder
    foreach ($t in $tables) {
        [void]$sb.Append("INSERT INTO #counts (Tbl, N) VALUES (N'" + $t.Replace("'", "''") + "', (SELECT COUNT(*) FROM " + $t + " WHERE AgencyId IN (SELECT Id FROM #orgs)));")
    }
    Exec $sb.ToString()
    Write-Host 'COUNT_BATCH_OK'

    $tx.Rollback()
    Write-Host 'OK'
}
finally {
    if ($tx.Connection) { try { $tx.Rollback() } catch {} }
    $q.Close()
}



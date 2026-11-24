Add-Type -AssemblyName System.Data
$q = New-Object System.Data.SqlClient.SqlConnection($env:AQSAT_TEST_CONNECTION)
$q.Open()

function Case($label, $useTx, $useParams) {
    $tx = $null
    if ($useTx) { $tx = $q.BeginTransaction() }
    try {
        $c = $q.CreateCommand()
        if ($tx) { $c.Transaction = $tx }
        $c.CommandText = "CREATE TABLE #t1 (Id INT); SELECT COUNT(*) FROM #t1;"
        if ($useParams) {
            $p = $c.CreateParameter(); $p.ParameterName = '@x'; $p.Value = 1
            [void]$c.Parameters.Add($p)
            $c.CommandText = "CREATE TABLE #t1 (Id INT); SELECT COUNT(*) FROM #t1 WHERE Id <> @x;"
        }
        $r = $c.ExecuteScalar()
        $c2 = $q.CreateCommand()
        if ($tx) { $c2.Transaction = $tx }
        $c2.CommandText = "SELECT OBJECT_ID('tempdb..#t1');"
        $o = $c2.ExecuteScalar()
        Write-Host ("{0}: count={1} objid={2}" -f $label, $r, $o)
    } finally {
        if ($tx) { try { $tx.Rollback() } catch {} }
        $c3 = $q.CreateCommand()
        $c3.CommandText = "IF OBJECT_ID('tempdb..#t1') IS NOT NULL DROP TABLE #t1;"
        try { $null = $c3.ExecuteNonQuery() } catch {}
    }
}

Case 'noTx,noParams' $false $false
Case 'noTx,params'   $false $true
Case 'tx,noParams'   $true  $false
Case 'tx,params'     $true  $true

$q.Close()

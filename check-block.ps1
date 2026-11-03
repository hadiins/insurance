Add-Type -AssemblyName System.Data

# Close leftovers from this session, if any.
if ($q) { try { $tx.Rollback() } catch {}; try { $q.Close() } catch {}; $q = $null }
if ($script:conn) { try { $script:conn.Close() } catch {}; $script:conn = $null }
[GC]::Collect()

function New-Conn { New-Object System.Data.SqlClient.SqlConnection($env:AQSAT_TEST_CONNECTION) }

# 1) Who is blocking?
$admin = New-Conn
$admin.Open()
$cmd = $admin.CreateCommand()
$cmd.CommandText = @"
SELECT s.session_id, s.status, s.open_transaction_count, s.host_name, s.program_name
FROM sys.dm_exec_sessions s
WHERE s.is_user_process = 1;
"@
$rd = $cmd.ExecuteReader()
while ($rd.Read()) {
    Write-Host ("SESSION {0} status={1} tx={2} host={3} prog={4}" -f $rd[0], $rd[1], $rd[2], $rd[3], $rd[4])
}
$rd.Close()

$cmd2 = $admin.CreateCommand()
$cmd2.CommandText = @"
SELECT request_session_id, resource_type, resource_database_id, request_mode, request_status
FROM sys.dm_tran_locks
WHERE resource_database_id = DB_ID();
"@
try {
    $rd2 = $cmd2.ExecuteReader()
    while ($rd2.Read()) {
        Write-Host ("LOCK sess={0} type={1} mode={2} status={3}" -f $rd2[0], $rd2[1], $rd2[3], $rd2[4])
    }
    $rd2.Close()
} catch { Write-Host ("LOCK_QUERY_ERR " + $_.Exception.Message) }

$admin.Close()

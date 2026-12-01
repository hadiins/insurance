using Aqsat.Infrastructure.Jobs;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Seed;
using Aqsat.UnitTests.DataModel;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aqsat.UnitTests.Deployment;

/// <summary>
/// Task 20's own check (docs/TASKS.md): "restore a backup into a clean container and confirm the
/// data. A backup never restored is not a backup." Docker isn't available in this environment, so
/// this exercises the identical BACKUP DATABASE / RESTORE DATABASE T-SQL against the same SQL
/// Server engine (LocalDB) a production container would run — a clean database standing in for a
/// clean container. See docs/RESTORE-RUNBOOK.md for the operator-facing procedure this proves out.
/// </summary>
[Collection(TestCollections.Base)]
public class DatabaseBackupJobTests
{
    [Fact]
    public async Task A_backup_written_by_the_job_restores_into_a_fresh_database_with_the_same_data()
    {
        await using var context = TestDbContextFactory.Create();
        var fixture = await DevSeeder.SeedAuthFixtureAsync(context);
        AgencyContext.Current = fixture.AgencyAId;

        var backupDirectory = CreateBackupDirectory("aqsat-backup-test");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Backup:Directory"] = backupDirectory,
                ["Backup:RetentionDays"] = "14",
            })
            .Build();

        // Scoped to this fixture's own four org rows, not a global COUNT(*) — Organizations grows
        // constantly from every other test's own DevSeeder call running concurrently in the same
        // shared LocalDB, so a global count read here and re-read after restore is inherently racy.
        var fixtureOrgIds = new[] { fixture.HeadquartersId, fixture.RegionalId, fixture.AgencyAId, fixture.AgencyBId };

        var job = new DatabaseBackupJob(context, configuration, TimeProvider.System, NullLogger<DatabaseBackupJob>.Instance);

        try
        {
            await job.RunAsync();

            // The job names backups after the connection's database — AqsatTest here, Aqsat in
            // production — so derive the pattern instead of hardcoding either name.
            var databaseName = context.Database.GetDbConnection().Database;
            var backupFiles = Directory.GetFiles(backupDirectory, $"{databaseName}-*.bak");
            Assert.Single(backupFiles);
            var backupFile = backupFiles[0];
            Assert.True(new FileInfo(backupFile).Length > 0);

            var restoredDbName = $"AqsatRestoreTest_{Guid.NewGuid():N}"[..30];

            await using var masterConnection = new SqlConnection(TestDbContextFactory.ConnectionTo("master"));
            await masterConnection.OpenAsync();

            try
            {
                // Discover the logical file names the backup carries — RESTORE needs them to remap
                // physical paths (WITH MOVE), the same discovery step docs/RESTORE-RUNBOOK.md walks
                // an operator through by hand.
                string dataLogicalName;
                string logLogicalName;
                await using (var fileListCommand = masterConnection.CreateCommand())
                {
                    fileListCommand.CommandText = "RESTORE FILELISTONLY FROM DISK = @path;";
                    fileListCommand.Parameters.AddWithValue("@path", backupFile);
                    await using var reader = await fileListCommand.ExecuteReaderAsync();
                    var names = new List<(string LogicalName, string Type)>();
                    while (await reader.ReadAsync())
                    {
                        names.Add((reader.GetString(reader.GetOrdinal("LogicalName")), reader.GetString(reader.GetOrdinal("Type"))));
                    }

                    dataLogicalName = names.First(n => n.Type == "D").LogicalName;
                    logLogicalName = names.First(n => n.Type == "L").LogicalName;
                }

                var dataFilePath = Path.Combine(backupDirectory, $"{restoredDbName}.mdf");
                var logFilePath = Path.Combine(backupDirectory, $"{restoredDbName}.ldf");

                await using (var restoreCommand = masterConnection.CreateCommand())
                {
                    restoreCommand.CommandText =
                        $"RESTORE DATABASE [{restoredDbName}] FROM DISK = @path " +
                        $"WITH MOVE '{dataLogicalName}' TO @dataPath, MOVE '{logLogicalName}' TO @logPath, REPLACE;";
                    restoreCommand.Parameters.AddWithValue("@path", backupFile);
                    restoreCommand.Parameters.AddWithValue("@dataPath", dataFilePath);
                    restoreCommand.Parameters.AddWithValue("@logPath", logFilePath);
                    await restoreCommand.ExecuteNonQueryAsync();
                }

                // Confirm the data — the whole point of the check. RLS's security policy is bound to
                // this specific database, so query the restored copy directly rather than through
                // AppDbContext (which targets the original test database, not the restored one).
                await using var restoredConnection = new SqlConnection(TestDbContextFactory.ConnectionTo(restoredDbName));
                await restoredConnection.OpenAsync();
                await using var countCommand = restoredConnection.CreateCommand();
                countCommand.CommandText = "SELECT COUNT(*) FROM Organizations WHERE Id IN (@id0, @id1, @id2, @id3);";
                for (var i = 0; i < fixtureOrgIds.Length; i++)
                {
                    countCommand.Parameters.AddWithValue($"@id{i}", fixtureOrgIds[i]);
                }

                var restoredFixtureOrgCount = (int)(await countCommand.ExecuteScalarAsync())!;

                Assert.Equal(fixtureOrgIds.Length, restoredFixtureOrgCount);
            }
            finally
            {
                await using var dropCommand = masterConnection.CreateCommand();
                dropCommand.CommandText =
                    $"IF DB_ID('{restoredDbName}') IS NOT NULL BEGIN ALTER DATABASE [{restoredDbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{restoredDbName}]; END";
                await dropCommand.ExecuteNonQueryAsync();
            }
        }
        finally
        {
            await DeleteBackupDirectoryBestEffortAsync(backupDirectory);
        }
    }

    [Fact]
    public async Task Retention_cleanup_deletes_only_backups_older_than_the_configured_window()
    {
        await using var context = TestDbContextFactory.Create();
        var fixture = await DevSeeder.SeedAuthFixtureAsync(context);
        AgencyContext.Current = fixture.AgencyAId;

        var backupDirectory = CreateBackupDirectory("aqsat-backup-retention");

        try
        {
            var databaseName = context.Database.GetDbConnection().Database;
            var oldFile = Path.Combine(backupDirectory, $"{databaseName}-20200101-000000.bak");
            var recentFile = Path.Combine(backupDirectory, $"{databaseName}-20200102-000000.bak");
            await File.WriteAllTextAsync(oldFile, "old");
            await File.WriteAllTextAsync(recentFile, "recent");
            File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-30));
            File.SetLastWriteTimeUtc(recentFile, DateTime.UtcNow.AddDays(-1));

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Backup:Directory"] = backupDirectory,
                    ["Backup:RetentionDays"] = "14",
                })
                .Build();
            var job = new DatabaseBackupJob(context, configuration, TimeProvider.System, NullLogger<DatabaseBackupJob>.Instance);

            await job.RunAsync();

            var remaining = Directory.GetFiles(backupDirectory, $"{databaseName}-*.bak").Select(Path.GetFileName).ToList();
            Assert.DoesNotContain(Path.GetFileName(oldFile), remaining);
            Assert.Contains(Path.GetFileName(recentFile), remaining);
            // Plus the fresh backup this run itself just wrote.
            Assert.Equal(2, remaining.Count);
        }
        finally
        {
            await DeleteBackupDirectoryBestEffortAsync(backupDirectory);
        }
    }

    /// <summary>
    /// Per-case backup directory. BACKUP DATABASE writes server-side, so the path the tests hand
    /// SQL Server must live on a filesystem SQL Server itself can see:
    /// <list type="bullet">
    /// <item>LocalDB (Windows dev): server and test share the machine, so the OS temp dir works.</item>
    /// <item>CI (Linux runner + SQL Server service container): the server sees only its own
    /// filesystem — a runner-side temp path is invisible to it and BACKUP succeeds while the
    /// runner-side assertion finds nothing. CI bind-mounts <c>/tmp/aqsat-backup-ci</c> into the
    /// service container and passes it via <c>AQSAT_BACKUP_DIRECTORY</c>; the tests use a
    /// GUID-suffixed subdir under it so concurrent cases stay isolated.</item>
    /// </list>
    /// The subdir is made world-writable on non-Windows hosts: the SQL Server process inside the CI
    /// service container runs as its own user, not as the test runner, so writing the .bak there
    /// needs the <i>other</i> write bit — not just owner/group.
    /// </summary>
    private static string CreateBackupDirectory(string prefix)
    {
        var root = Environment.GetEnvironmentVariable("AQSAT_BACKUP_DIRECTORY");
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.GetTempPath();
        }

        var directory = Path.Combine(root, $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        if (OperatingSystem.IsWindows())
        {
            // Same reason as the chmod below: the SQL Server service account (e.g. NT Service\MSSQLSERVER)
            // is not the test runner, and a workspace-local TEMP doesn't inherit an ACE it can write
            // through. Grant Everyone modify on this throwaway test subdir only.
            var info = new DirectoryInfo(directory);
            var acl = info.GetAccessControl();
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
                System.Security.AccessControl.FileSystemRights.Modify,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None,
                System.Security.AccessControl.AccessControlType.Allow));
            info.SetAccessControl(acl);
            return directory;
        }

        // An explicit chmod, not a create-time UnixFileMode: mkdir's mode argument is filtered by
        // the process umask (the CI runner's 022 turns 0777 into 0755), and the SQL Server user
        // cannot write into a 0755 directory — BACKUP DATABASE then fails with "Cannot open backup
        // device ... Operating system error 5(Access is denied.)". chmod is not umask-filtered.
        File.SetUnixFileMode(directory, BackupDirectoryMode);
        return directory;
    }

    /// <summary>
    /// <c>rwxrwxrwx</c> — see <see cref="CreateBackupDirectory"/> for why the "other" bits matter.
    /// </summary>
    private const UnixFileMode BackupDirectoryMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    /// <summary>
    /// Temp cleanup is best-effort by design. SQL Server holds a read handle on a .bak until it is
    /// finished with it, and that release is not synchronous with the command returning — so a
    /// recursive delete can hit <c>IOException : The process cannot access the file ... because it is
    /// being used by another process</c>. Cleanup failing must never turn a passing check red (the
    /// task's own check is "restore the backup and confirm the data"), so this retries briefly and
    /// then gives up; SerilogTailReaderTests.Dispose swallows the same race for its log files.
    /// </summary>
    private static async Task DeleteBackupDirectoryBestEffortAsync(string backupDirectory)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.Delete(backupDirectory, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 4)
            {
                await Task.Delay(200);
            }
            catch (IOException)
            {
                // Still locked after the retries; the OS cleans temp anyway.
            }
        }
    }
}

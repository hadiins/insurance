using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DatabaseSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Snapshot reads for READ COMMITTED. Without this a report scanning installments or
            // payments takes shared locks that block payment recording, and payment recording
            // blocks the report; the symptom is timeouts and deadlocks under exactly the load this
            // product is bought for. It must be on from the start: turning it on later needs
            // exclusive database access, i.e. a maintenance window.
            migrationBuilder.Sql(
                """
                IF (SELECT is_read_committed_snapshot_on FROM sys.databases WHERE database_id = DB_ID()) = 0
                    ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON;
                """,
                suppressTransaction: true);

            migrationBuilder.Sql(
                """
                IF (SELECT snapshot_isolation_state FROM sys.databases WHERE database_id = DB_ID()) <> 1
                    ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON;
                """,
                suppressTransaction: true);

            // A large import or a bulk index build must not make every query wait on a statistics
            // update. Queries that need fresh stats simply wait for the async update instead.
            //
            // NOTE: "optimize for ad hoc workloads" is deliberately absent — it is an INSTANCE
            // setting (sp_configure), not a database option, so there is no ALTER DATABASE for it:
            // EXEC sp_configure 'optimize for ad hoc workloads', 1; RECONFIGURE;
            migrationBuilder.Sql(
                "ALTER DATABASE CURRENT SET AUTO_UPDATE_STATISTICS_ASYNC ON;",
                suppressTransaction: true);

            // Sequential clustered keys still contend on the last page under concurrent inserts,
            // and every one of these tables is a sequential-key insert pattern. OPTIMIZE_FOR_
            // SEQUENTIAL_KEY is the SQL Server 2019+ mitigation; ALTER INDEX ... SET applies it
            // without rebuilding. The column doesn't exist on older servers, so it is guarded.
            migrationBuilder.Sql(
                """
                IF EXISTS (SELECT 1 FROM sys.all_columns
                           WHERE object_id = OBJECT_ID('sys.indexes') AND name = 'optimize_for_sequential_key')
                BEGIN
                    DECLARE @sql nvarchar(max) = N'';
                    SELECT @sql = @sql
                        + N'ALTER INDEX ' + QUOTENAME(i.name)
                        + N' ON ' + QUOTENAME(s.name) + N'.' + QUOTENAME(t.name)
                        + N' SET (OPTIMIZE_FOR_SEQUENTIAL_KEY = ON);' + NCHAR(10)
                    FROM sys.indexes i
                    JOIN sys.tables t ON t.object_id = i.object_id
                    JOIN sys.schemas s ON s.schema_id = t.schema_id
                    WHERE i.type = 1
                      AND i.is_hypothetical = 0
                      AND i.optimize_for_sequential_key = 0
                      AND t.is_ms_shipped = 0;

                    IF @sql <> N''
                        EXEC sp_executesql @sql;
                END
                """,
                suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Only the isolation settings are reverted. OPTIMIZE FOR AD HOC WORKLOADS and async
            // statistics are safe defaults that no earlier migration contradicted.
            migrationBuilder.Sql(
                "ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT OFF;",
                suppressTransaction: true);

            migrationBuilder.Sql(
                "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION OFF;",
                suppressTransaction: true);
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RecordLockSequentialKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_RecordLocks",
                table: "RecordLocks");

            migrationBuilder.AlterColumn<Guid>(
                name: "Id",
                table: "RecordLocks",
                type: "uniqueidentifier",
                nullable: false,
                defaultValueSql: "NEWSEQUENTIALID()",
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AddColumn<long>(
                name: "BizId",
                table: "RecordLocks",
                type: "bigint",
                nullable: false,
                defaultValue: 0L)
                .Annotation("SqlServer:Identity", "1, 1");

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "RecordLocks",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AddPrimaryKey(
                name: "PK_RecordLocks",
                table: "RecordLocks",
                column: "Id")
                .Annotation("SqlServer:Clustered", false);

            migrationBuilder.CreateIndex(
                name: "IX_RecordLocks_BizId",
                table: "RecordLocks",
                column: "BizId",
                unique: true)
                .Annotation("SqlServer:Clustered", true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_RecordLocks",
                table: "RecordLocks");

            migrationBuilder.DropIndex(
                name: "IX_RecordLocks_BizId",
                table: "RecordLocks");

            migrationBuilder.DropColumn(
                name: "BizId",
                table: "RecordLocks");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "RecordLocks");

            migrationBuilder.AlterColumn<Guid>(
                name: "Id",
                table: "RecordLocks",
                type: "uniqueidentifier",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldDefaultValueSql: "NEWSEQUENTIALID()");

            migrationBuilder.AddPrimaryKey(
                name: "PK_RecordLocks",
                table: "RecordLocks",
                column: "Id");
        }
    }
}

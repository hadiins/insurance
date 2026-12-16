using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MarketerDigest : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "DigestDate",
                table: "ReminderLogs",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "MarketerId",
                table: "ReminderLogs",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MarketerDigestIntervalDays",
                table: "OrgSettings",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_ReminderLogs_AgencyId_MarketerId_DigestDate",
                table: "ReminderLogs",
                columns: new[] { "AgencyId", "MarketerId", "DigestDate" },
                unique: true,
                filter: "[MarketerId] IS NOT NULL AND [IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_ReminderLogs_MarketerId",
                table: "ReminderLogs",
                column: "MarketerId");

            migrationBuilder.AddForeignKey(
                name: "FK_ReminderLogs_Marketers_MarketerId",
                table: "ReminderLogs",
                column: "MarketerId",
                principalTable: "Marketers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ReminderLogs_Marketers_MarketerId",
                table: "ReminderLogs");

            migrationBuilder.DropIndex(
                name: "IX_ReminderLogs_AgencyId_MarketerId_DigestDate",
                table: "ReminderLogs");

            migrationBuilder.DropIndex(
                name: "IX_ReminderLogs_MarketerId",
                table: "ReminderLogs");

            migrationBuilder.DropColumn(
                name: "DigestDate",
                table: "ReminderLogs");

            migrationBuilder.DropColumn(
                name: "MarketerId",
                table: "ReminderLogs");

            migrationBuilder.DropColumn(
                name: "MarketerDigestIntervalDays",
                table: "OrgSettings");
        }
    }
}

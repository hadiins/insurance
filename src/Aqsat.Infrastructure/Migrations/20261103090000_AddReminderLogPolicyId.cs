using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddReminderLogPolicyId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Anchors the deferred down-payment reminder (owner decision 2026-11-02): exactly one of
            // InstallmentId/RenewalWatchId/PolicyId is set, per-recipient dedupe keyed on (policy, offset).
            migrationBuilder.AddColumn<Guid>(
                name: "PolicyId",
                table: "ReminderLogs",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReminderLogs_PolicyId",
                table: "ReminderLogs",
                column: "PolicyId");

            migrationBuilder.CreateIndex(
                name: "IX_ReminderLogs_AgencyId_PolicyId_OffsetDays_RecipientType",
                table: "ReminderLogs",
                columns: new[] { "AgencyId", "PolicyId", "OffsetDays", "RecipientType" },
                unique: true,
                filter: "[PolicyId] IS NOT NULL AND [InstallmentId] IS NULL AND [IsDeleted] = 0");

            migrationBuilder.AddForeignKey(
                name: "FK_ReminderLogs_Policies_PolicyId",
                table: "ReminderLogs",
                column: "PolicyId",
                principalTable: "Policies",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ReminderLogs_Policies_PolicyId",
                table: "ReminderLogs");

            migrationBuilder.DropIndex(
                name: "IX_ReminderLogs_AgencyId_PolicyId_OffsetDays_RecipientType",
                table: "ReminderLogs");

            migrationBuilder.DropColumn(
                name: "PolicyId",
                table: "ReminderLogs");
        }
    }
}

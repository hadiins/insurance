using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ScaleHardening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_ReminderLogs",
                table: "ReminderLogs");

            migrationBuilder.DropIndex(
                name: "IX_ReminderLogs_AgencyId",
                table: "ReminderLogs");

            migrationBuilder.DropIndex(
                name: "IX_ReminderLogs_BizId",
                table: "ReminderLogs");

            migrationBuilder.DropIndex(
                name: "IX_Payments_AgencyId",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Payments_AgencyId_InstallmentIdHint_PaidOn_Amount",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_PaymentAllocations_AgencyId",
                table: "PaymentAllocations");

            migrationBuilder.DropIndex(
                name: "IX_Installments_AgencyId",
                table: "Installments");

            migrationBuilder.DropIndex(
                name: "IX_CommissionEntries_AgencyId",
                table: "CommissionEntries");

            migrationBuilder.DropPrimaryKey(
                name: "PK_AuditEntries",
                table: "AuditEntries");

            migrationBuilder.AddColumn<Guid>(
                name: "ClientRequestId",
                table: "Payments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_ReminderLogs",
                table: "ReminderLogs",
                columns: new[] { "Id", "SentAt" })
                .Annotation("SqlServer:Clustered", false);

            migrationBuilder.AddPrimaryKey(
                name: "PK_AuditEntries",
                table: "AuditEntries",
                columns: new[] { "Id", "OccurredAt" })
                .Annotation("SqlServer:Clustered", false);

            migrationBuilder.CreateIndex(
                name: "IX_ReminderLogs_AgencyId_SentAt",
                table: "ReminderLogs",
                columns: new[] { "AgencyId", "SentAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ReminderLogs_BizId",
                table: "ReminderLogs",
                column: "BizId",
                unique: true)
                .Annotation("SqlServer:Clustered", false);

            migrationBuilder.CreateIndex(
                name: "IX_ReminderLogs_SentAt_BizId",
                table: "ReminderLogs",
                columns: new[] { "SentAt", "BizId" },
                unique: true)
                .Annotation("SqlServer:Clustered", true);

            migrationBuilder.CreateIndex(
                name: "IX_Payments_AgencyId_ClientRequestId",
                table: "Payments",
                columns: new[] { "AgencyId", "ClientRequestId" },
                unique: true,
                filter: "[ClientRequestId] IS NOT NULL AND [IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_AgencyId_InstallmentIdHint_PaidOn",
                table: "Payments",
                columns: new[] { "AgencyId", "InstallmentIdHint", "PaidOn" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_AgencyId_PaidOn",
                table: "Payments",
                columns: new[] { "AgencyId", "PaidOn" });

            migrationBuilder.CreateIndex(
                name: "IX_Installments_AgencyId_Status_DueDate",
                table: "Installments",
                columns: new[] { "AgencyId", "Status", "DueDate" })
                .Annotation("SqlServer:Include", new[] { "Amount", "PaidAmount", "PolicyId" });

            migrationBuilder.CreateIndex(
                name: "IX_CommissionEntries_AgencyId_Status_EligibleAt",
                table: "CommissionEntries",
                columns: new[] { "AgencyId", "Status", "EligibleAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_AgencyId_OccurredAt",
                table: "AuditEntries",
                columns: new[] { "AgencyId", "OccurredAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_OccurredAt_Id",
                table: "AuditEntries",
                columns: new[] { "OccurredAt", "Id" },
                unique: true)
                .Annotation("SqlServer:Clustered", true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_ReminderLogs",
                table: "ReminderLogs");

            migrationBuilder.DropIndex(
                name: "IX_ReminderLogs_AgencyId_SentAt",
                table: "ReminderLogs");

            migrationBuilder.DropIndex(
                name: "IX_ReminderLogs_BizId",
                table: "ReminderLogs");

            migrationBuilder.DropIndex(
                name: "IX_ReminderLogs_SentAt_BizId",
                table: "ReminderLogs");

            migrationBuilder.DropIndex(
                name: "IX_Payments_AgencyId_ClientRequestId",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Payments_AgencyId_InstallmentIdHint_PaidOn",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Payments_AgencyId_PaidOn",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Installments_AgencyId_Status_DueDate",
                table: "Installments");

            migrationBuilder.DropIndex(
                name: "IX_CommissionEntries_AgencyId_Status_EligibleAt",
                table: "CommissionEntries");

            migrationBuilder.DropPrimaryKey(
                name: "PK_AuditEntries",
                table: "AuditEntries");

            migrationBuilder.DropIndex(
                name: "IX_AuditEntries_AgencyId_OccurredAt",
                table: "AuditEntries");

            migrationBuilder.DropIndex(
                name: "IX_AuditEntries_OccurredAt_Id",
                table: "AuditEntries");

            migrationBuilder.DropColumn(
                name: "ClientRequestId",
                table: "Payments");

            migrationBuilder.AddPrimaryKey(
                name: "PK_ReminderLogs",
                table: "ReminderLogs",
                column: "Id")
                .Annotation("SqlServer:Clustered", false);

            migrationBuilder.AddPrimaryKey(
                name: "PK_AuditEntries",
                table: "AuditEntries",
                column: "Id");

            migrationBuilder.CreateIndex(
                name: "IX_ReminderLogs_AgencyId",
                table: "ReminderLogs",
                column: "AgencyId");

            migrationBuilder.CreateIndex(
                name: "IX_ReminderLogs_BizId",
                table: "ReminderLogs",
                column: "BizId",
                unique: true)
                .Annotation("SqlServer:Clustered", true);

            migrationBuilder.CreateIndex(
                name: "IX_Payments_AgencyId",
                table: "Payments",
                column: "AgencyId");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_AgencyId_InstallmentIdHint_PaidOn_Amount",
                table: "Payments",
                columns: new[] { "AgencyId", "InstallmentIdHint", "PaidOn", "Amount" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_AgencyId",
                table: "PaymentAllocations",
                column: "AgencyId");

            migrationBuilder.CreateIndex(
                name: "IX_Installments_AgencyId",
                table: "Installments",
                column: "AgencyId");

            migrationBuilder.CreateIndex(
                name: "IX_CommissionEntries_AgencyId",
                table: "CommissionEntries",
                column: "AgencyId");
        }
    }
}

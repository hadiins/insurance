using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerReceivableSettlement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CustomerReceivableId",
                table: "Payments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PaidAmount",
                table: "CustomerReceivables",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateOnly>(
                name: "SettledOn",
                table: "CustomerReceivables",
                type: "date",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payments_AgencyId_CustomerReceivableId",
                table: "Payments",
                columns: new[] { "AgencyId", "CustomerReceivableId" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_CustomerReceivableId",
                table: "Payments",
                column: "CustomerReceivableId");

            migrationBuilder.AddForeignKey(
                name: "FK_Payments_CustomerReceivables_CustomerReceivableId",
                table: "Payments",
                column: "CustomerReceivableId",
                principalTable: "CustomerReceivables",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Payments_CustomerReceivables_CustomerReceivableId",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Payments_AgencyId_CustomerReceivableId",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Payments_CustomerReceivableId",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "CustomerReceivableId",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "PaidAmount",
                table: "CustomerReceivables");

            migrationBuilder.DropColumn(
                name: "SettledOn",
                table: "CustomerReceivables");
        }
    }
}

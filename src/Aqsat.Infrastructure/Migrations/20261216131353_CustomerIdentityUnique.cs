using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CustomerIdentityUnique : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Customers_AgencyId_NationalId",
                table: "Customers");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_AgencyId_NationalId",
                table: "Customers",
                columns: new[] { "AgencyId", "NationalId" },
                unique: true,
                filter: "[IsDeleted] = 0 AND [NationalId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_AgencyId_PassportNumber",
                table: "Customers",
                columns: new[] { "AgencyId", "PassportNumber" },
                unique: true,
                filter: "[IsDeleted] = 0 AND [PassportNumber] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Customers_AgencyId_NationalId",
                table: "Customers");

            migrationBuilder.DropIndex(
                name: "IX_Customers_AgencyId_PassportNumber",
                table: "Customers");

            migrationBuilder.CreateIndex(
                name: "IX_Customers_AgencyId_NationalId",
                table: "Customers",
                columns: new[] { "AgencyId", "NationalId" });
        }
    }
}

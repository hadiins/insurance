using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ExemptForeignPassportPostalCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<bool>(
                name: "IsProfileComplete",
                table: "Customers",
                type: "bit",
                nullable: false,
                computedColumnSql: "CASE WHEN COALESCE([NationalId], [PassportNumber]) IS NOT NULL AND [Mobile] IS NOT NULL AND [Address] IS NOT NULL AND [FirstName] IS NOT NULL AND [LastName] IS NOT NULL AND ([Kind] = 3 OR [PostalCode] IS NOT NULL) THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END",
                stored: true,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldComputedColumnSql: "CASE WHEN COALESCE([NationalId], [PassportNumber]) IS NOT NULL AND [Mobile] IS NOT NULL AND [Address] IS NOT NULL AND [PostalCode] IS NOT NULL AND [FirstName] IS NOT NULL AND [LastName] IS NOT NULL THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END",
                oldStored: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<bool>(
                name: "IsProfileComplete",
                table: "Customers",
                type: "bit",
                nullable: false,
                computedColumnSql: "CASE WHEN COALESCE([NationalId], [PassportNumber]) IS NOT NULL AND [Mobile] IS NOT NULL AND [Address] IS NOT NULL AND [PostalCode] IS NOT NULL AND [FirstName] IS NOT NULL AND [LastName] IS NOT NULL THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END",
                stored: true,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldComputedColumnSql: "CASE WHEN COALESCE([NationalId], [PassportNumber]) IS NOT NULL AND [Mobile] IS NOT NULL AND [Address] IS NOT NULL AND [FirstName] IS NOT NULL AND [LastName] IS NOT NULL AND ([Kind] = 3 OR [PostalCode] IS NOT NULL) THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END",
                oldStored: true);
        }
    }
}

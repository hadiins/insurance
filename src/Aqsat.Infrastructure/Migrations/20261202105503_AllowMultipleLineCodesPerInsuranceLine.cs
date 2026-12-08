using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AllowMultipleLineCodesPerInsuranceLine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InsuranceLineCodes_AgencyId_InsurerName_InsuranceLineId",
                table: "InsuranceLineCodes");

            migrationBuilder.AddColumn<bool>(
                name: "IsDefault",
                table: "InsuranceLineCodes",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "InsuranceLineCodes",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true);

            // Until now a line could hold exactly one code, so mark that existing code as the
            // line's preselected one — the issuance form keeps behaving exactly as before.
            migrationBuilder.Sql("""
                ;WITH ranked AS (
                    SELECT Id, ROW_NUMBER() OVER (
                        PARTITION BY AgencyId, InsurerName, InsuranceLineId
                        ORDER BY Code) AS rn
                    FROM InsuranceLineCodes
                    WHERE IsDeleted = 0
                )
                UPDATE c SET IsDefault = 1
                FROM InsuranceLineCodes c
                INNER JOIN ranked r ON r.Id = c.Id
                WHERE r.rn = 1;
                """);

            // Titles the agency already implicitly used, so the new column isn't empty on installs
            // that were seeded before this migration.
            migrationBuilder.Sql("""
                UPDATE InsuranceLineCodes SET Title = N'بدنه — خودرو'
                WHERE Code = N'1120' AND InsurerName = N'پارسیان' AND Title IS NULL;
                UPDATE InsuranceLineCodes SET Title = N'آتش‌سوزی — ساختمان'
                WHERE Code = N'2210' AND InsurerName = N'پارسیان' AND Title IS NULL;
                UPDATE InsuranceLineCodes SET Title = N'مسئولیت کارفرما'
                WHERE Code = N'3310' AND InsurerName = N'پارسیان' AND Title IS NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_InsuranceLineCodes_AgencyId_InsurerName_InsuranceLineId",
                table: "InsuranceLineCodes",
                columns: new[] { "AgencyId", "InsurerName", "InsuranceLineId" },
                unique: true,
                filter: "[IsDeleted] = 0 AND [IsDefault] = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InsuranceLineCodes_AgencyId_InsurerName_InsuranceLineId",
                table: "InsuranceLineCodes");

            migrationBuilder.DropColumn(
                name: "IsDefault",
                table: "InsuranceLineCodes");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "InsuranceLineCodes");

            migrationBuilder.CreateIndex(
                name: "IX_InsuranceLineCodes_AgencyId_InsurerName_InsuranceLineId",
                table: "InsuranceLineCodes",
                columns: new[] { "AgencyId", "InsurerName", "InsuranceLineId" },
                unique: true,
                filter: "[IsDeleted] = 0");
        }
    }
}

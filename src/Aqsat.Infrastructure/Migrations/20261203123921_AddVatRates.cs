using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddVatRates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "VatAmount",
                table: "Policies",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "VatRates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    RatePercent = table.Column<decimal>(type: "decimal(9,4)", precision: 9, scale: 4, nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    EffectiveTo = table.Column<DateOnly>(type: "date", nullable: true),
                    BizId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VatRates", x => x.Id)
                        .Annotation("SqlServer:Clustered", false);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VatRates_AgencyId",
                table: "VatRates",
                column: "AgencyId");

            migrationBuilder.CreateIndex(
                name: "IX_VatRates_AgencyId_EffectiveFrom",
                table: "VatRates",
                columns: new[] { "AgencyId", "EffectiveFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_VatRates_BizId",
                table: "VatRates",
                column: "BizId",
                unique: true)
                .Annotation("SqlServer:Clustered", true);

            // CLAUDE.md rule 10 — AgencyId isolation is DB-side RLS, exactly like every other
            // agency-scoped table (same ALTER the AgencyCommissionRates migration ran). A new
            // agency-scoped table without the policy is a cross-agency data leak, not a cosmetic gap.
            migrationBuilder.Sql(
                "ALTER SECURITY POLICY dbo.AgencyAccessPolicy " +
                "ADD FILTER PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.VatRates, " +
                "ADD BLOCK PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.VatRates AFTER INSERT, " +
                "ADD BLOCK PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.VatRates AFTER UPDATE;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The policy must lose its predicates before the table they point at disappears.
            migrationBuilder.Sql(
                "ALTER SECURITY POLICY dbo.AgencyAccessPolicy " +
                "DROP FILTER PREDICATE ON dbo.VatRates, " +
                "DROP BLOCK PREDICATE ON dbo.VatRates AFTER INSERT, " +
                "DROP BLOCK PREDICATE ON dbo.VatRates AFTER UPDATE;");

            migrationBuilder.DropTable(
                name: "VatRates");

            migrationBuilder.DropColumn(
                name: "VatAmount",
                table: "Policies");
        }
    }
}

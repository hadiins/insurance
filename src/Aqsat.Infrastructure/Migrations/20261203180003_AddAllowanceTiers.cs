using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAllowanceTiers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AllowanceTiers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    MinDaysOverdue = table.Column<int>(type: "int", nullable: false),
                    Percent = table.Column<decimal>(type: "decimal(9,4)", precision: 9, scale: 4, nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    BizId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AllowanceTiers", x => x.Id)
                        .Annotation("SqlServer:Clustered", false);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AllowanceTiers_AgencyId",
                table: "AllowanceTiers",
                column: "AgencyId");

            migrationBuilder.CreateIndex(
                name: "IX_AllowanceTiers_AgencyId_EffectiveFrom_MinDaysOverdue",
                table: "AllowanceTiers",
                columns: new[] { "AgencyId", "EffectiveFrom", "MinDaysOverdue" });

            migrationBuilder.CreateIndex(
                name: "IX_AllowanceTiers_BizId",
                table: "AllowanceTiers",
                column: "BizId",
                unique: true)
                .Annotation("SqlServer:Clustered", true);

            // CLAUDE.md rule 10 — AgencyId isolation is DB-side RLS, exactly like every other
            // agency-scoped table (same ALTER the AgencyCommissionRates and AddVatRates
            // migrations ran). A new agency-scoped table without the policy is a cross-agency
            // data leak, not a cosmetic gap.
            migrationBuilder.Sql(
                "ALTER SECURITY POLICY dbo.AgencyAccessPolicy " +
                "ADD FILTER PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.AllowanceTiers, " +
                "ADD BLOCK PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.AllowanceTiers AFTER INSERT, " +
                "ADD BLOCK PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.AllowanceTiers AFTER UPDATE;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The policy must lose its predicates before the table they point at disappears.
            migrationBuilder.Sql(
                "ALTER SECURITY POLICY dbo.AgencyAccessPolicy " +
                "DROP FILTER PREDICATE ON dbo.AllowanceTiers, " +
                "DROP BLOCK PREDICATE ON dbo.AllowanceTiers AFTER INSERT, " +
                "DROP BLOCK PREDICATE ON dbo.AllowanceTiers AFTER UPDATE;");

            migrationBuilder.DropTable(
                name: "AllowanceTiers");
        }
    }
}

using System;
using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <summary>
    /// مطالبه از مشتری: when a policy is cancelled, the premium share for the elapsed coverage
    /// period minus the money actually collected becomes an open customer debt. The cancelled
    /// policy's installments are closed at the paid amount, so this table is where that debt
    /// survives for the customer file and the aging report. RLS mirrors every other agency-scoped
    /// table via AgencyAccessPolicy.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261215120000_AddCustomerReceivables")]
    public partial class AddCustomerReceivables : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CustomerReceivables",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,0)", precision: 18, scale: 0, nullable: false),
                    IssuedOn = table.Column<DateOnly>(type: "date", nullable: false),
                    Status = table.Column<byte>(type: "tinyint", nullable: false),
                    BizId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerReceivables", x => x.Id)
                        .Annotation("SqlServer:Clustered", false);
                    table.ForeignKey(
                        name: "FK_CustomerReceivables_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CustomerReceivables_Policies_PolicyId",
                        column: x => x.PolicyId,
                        principalTable: "Policies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerReceivables_AgencyId",
                table: "CustomerReceivables",
                column: "AgencyId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerReceivables_AgencyId_CustomerId",
                table: "CustomerReceivables",
                columns: new[] { "AgencyId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerReceivables_AgencyId_PolicyId",
                table: "CustomerReceivables",
                columns: new[] { "AgencyId", "PolicyId" });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerReceivables_AgencyId_Status",
                table: "CustomerReceivables",
                columns: new[] { "AgencyId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerReceivables_BizId",
                table: "CustomerReceivables",
                column: "BizId",
                unique: true)
                .Annotation("SqlServer:Clustered", true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerReceivables_CustomerId",
                table: "CustomerReceivables",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerReceivables_PolicyId",
                table: "CustomerReceivables",
                column: "PolicyId");

            migrationBuilder.Sql(
                "ALTER SECURITY POLICY dbo.AgencyAccessPolicy " +
                "ADD FILTER PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.CustomerReceivables, " +
                "ADD BLOCK PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.CustomerReceivables AFTER INSERT, " +
                "ADD BLOCK PREDICATE dbo.fn_AgencyAccessPredicate(AgencyId) ON dbo.CustomerReceivables AFTER UPDATE;");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "ALTER SECURITY POLICY dbo.AgencyAccessPolicy " +
                "DROP FILTER PREDICATE ON dbo.CustomerReceivables, " +
                "DROP BLOCK PREDICATE ON dbo.CustomerReceivables AFTER INSERT, " +
                "DROP BLOCK PREDICATE ON dbo.CustomerReceivables AFTER UPDATE;");

            migrationBuilder.DropTable(
                name: "CustomerReceivables");
        }
    }
}

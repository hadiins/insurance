using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOccupationAndLineOccupationFlag : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "OccupationId",
                table: "PropertySubjects",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresOccupation",
                table: "InsuranceLines",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "Occupations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ClassTier = table.Column<int>(type: "int", nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    BizId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Occupations", x => x.Id)
                        .Annotation("SqlServer:Clustered", false);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PropertySubjects_OccupationId",
                table: "PropertySubjects",
                column: "OccupationId");

            migrationBuilder.CreateIndex(
                name: "IX_Occupations_BizId",
                table: "Occupations",
                column: "BizId",
                unique: true)
                .Annotation("SqlServer:Clustered", true);

            migrationBuilder.CreateIndex(
                name: "IX_Occupations_Title",
                table: "Occupations",
                column: "Title",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_PropertySubjects_Occupations_OccupationId",
                table: "PropertySubjects",
                column: "OccupationId",
                principalTable: "Occupations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Data fix: any database seeded before this migration already has MASOOLIYAT*/HAVADES/ATASH
            // rows from InsuranceLineSeeder with the old (false) flags — the seeder itself is idempotent
            // and will not revisit them, so the flip to RequiresProperty/RequiresOccupation = 1 happens here.
            migrationBuilder.Sql(@"
                UPDATE [InsuranceLines]
                SET [RequiresProperty] = 1, [RequiresOccupation] = 1
                WHERE [Code] IN ('MASOOLIYAT', 'MASOOLIYAT_KARFARMA', 'MASOOLIYAT_HERFEI', 'MASOOLIYAT_OMOMI', 'HAVADES');

                UPDATE [InsuranceLines]
                SET [RequiresOccupation] = 1
                WHERE [Code] = 'ATASH';
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PropertySubjects_Occupations_OccupationId",
                table: "PropertySubjects");

            migrationBuilder.DropTable(
                name: "Occupations");

            migrationBuilder.DropIndex(
                name: "IX_PropertySubjects_OccupationId",
                table: "PropertySubjects");

            migrationBuilder.DropColumn(
                name: "OccupationId",
                table: "PropertySubjects");

            migrationBuilder.DropColumn(
                name: "RequiresOccupation",
                table: "InsuranceLines");
        }
    }
}

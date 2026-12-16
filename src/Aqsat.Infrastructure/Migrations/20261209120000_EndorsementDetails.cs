using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class EndorsementDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "LeviesDelta",
                table: "Endorsements",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateIndex(
                name: "IX_Endorsements_AgencyId_EndorsementNo",
                table: "Endorsements",
                columns: new[] { "AgencyId", "EndorsementNo" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Endorsements_AgencyId_EndorsementNo",
                table: "Endorsements");

            migrationBuilder.DropColumn(
                name: "LeviesDelta",
                table: "Endorsements");
        }
    }
}

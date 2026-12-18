using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBaleModuleEnabled : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BaleBotToken",
                table: "OrgSettings",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "BaleEnabled",
                table: "OrgSettings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "BaleModuleEnabled",
                table: "OrgSettings",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "BaleWebhookToken",
                table: "OrgSettings",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BaleLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    ChatId = table.Column<long>(type: "bigint", nullable: false),
                    BaleUserId = table.Column<long>(type: "bigint", nullable: true),
                    Mobile = table.Column<string>(type: "nvarchar(15)", maxLength: 15, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    MarketerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LinkedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    RevokedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    BizId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BaleLinks", x => x.Id)
                        .Annotation("SqlServer:Clustered", false);
                    table.ForeignKey(
                        name: "FK_BaleLinks_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BaleLinks_Marketers_MarketerId",
                        column: x => x.MarketerId,
                        principalTable: "Marketers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BaleWebhookTokenIndex",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false, defaultValueSql: "NEWSEQUENTIALID()"),
                    Token = table.Column<string>(type: "nvarchar(43)", maxLength: 43, nullable: false),
                    AgencyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BizId = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BaleWebhookTokenIndex", x => x.Id)
                        .Annotation("SqlServer:Clustered", false);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BaleLinks_AgencyId",
                table: "BaleLinks",
                column: "AgencyId");

            migrationBuilder.CreateIndex(
                name: "IX_BaleLinks_AgencyId_ChatId",
                table: "BaleLinks",
                columns: new[] { "AgencyId", "ChatId" },
                unique: true,
                filter: "[IsDeleted] = 0 AND [IsActive] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_BaleLinks_AgencyId_CustomerId",
                table: "BaleLinks",
                columns: new[] { "AgencyId", "CustomerId" });

            migrationBuilder.CreateIndex(
                name: "IX_BaleLinks_AgencyId_MarketerId",
                table: "BaleLinks",
                columns: new[] { "AgencyId", "MarketerId" });

            migrationBuilder.CreateIndex(
                name: "IX_BaleLinks_BizId",
                table: "BaleLinks",
                column: "BizId",
                unique: true)
                .Annotation("SqlServer:Clustered", true);

            migrationBuilder.CreateIndex(
                name: "IX_BaleLinks_CustomerId",
                table: "BaleLinks",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_BaleLinks_MarketerId",
                table: "BaleLinks",
                column: "MarketerId");

            migrationBuilder.CreateIndex(
                name: "IX_BaleWebhookTokenIndex_AgencyId",
                table: "BaleWebhookTokenIndex",
                column: "AgencyId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BaleWebhookTokenIndex_BizId",
                table: "BaleWebhookTokenIndex",
                column: "BizId",
                unique: true)
                .Annotation("SqlServer:Clustered", true);

            migrationBuilder.CreateIndex(
                name: "IX_BaleWebhookTokenIndex_Token",
                table: "BaleWebhookTokenIndex",
                column: "Token",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BaleLinks");

            migrationBuilder.DropTable(
                name: "BaleWebhookTokenIndex");

            migrationBuilder.DropColumn(
                name: "BaleBotToken",
                table: "OrgSettings");

            migrationBuilder.DropColumn(
                name: "BaleEnabled",
                table: "OrgSettings");

            migrationBuilder.DropColumn(
                name: "BaleModuleEnabled",
                table: "OrgSettings");

            migrationBuilder.DropColumn(
                name: "BaleWebhookToken",
                table: "OrgSettings");
        }
    }
}

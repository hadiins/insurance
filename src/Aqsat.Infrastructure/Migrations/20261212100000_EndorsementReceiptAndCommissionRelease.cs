using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <summary>
    /// ستون‌های ارتباطی دریافت و پورسانت:
    ///
    /// ۱) Payments.EndorsementId — پیوند هر دریافت به الحاقیه‌ای که بابت آن وصول شده است. بدون این
    /// ستون، سقف «مبلغ قابل دریافت هر الحاقیه» فقط با حدس از تاریخ‌ها قابل کنترل بود. nullable
    /// است چون همهٔ دریافت‌های قبلی (و دریافت‌های عادی) به الحاقیه گره نمی‌خورند.
    ///
    /// ۲) AgencyCommissionEntries.ReleasedAmount — بخش آزادشدهٔ سهم پورسانت نمایندگی. کمیسیون با
    /// وصول و به نسبت مبلغ وصول‌شده Payable می‌شود، پس یک ستون عددی لازم است؛ وضعیت (Pending/
    /// Payable/Paid) فقط چرخهٔ کلی را نشان می‌دهد. پیش‌فرض ۰ برای ردیف‌های موجود؛ سهم‌های
    /// تسویه‌شدهٔ اقساطی در جریان عادی وصول ستون را با مبلغ کامل همگام می‌کنند.
    ///
    /// صفت‌های [DbContext]/[Migration] مثل مهاجرت قبلی در همین فایل هستند.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261212100000_EndorsementReceiptAndCommissionRelease")]
    public partial class EndorsementReceiptAndCommissionRelease : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ReleasedAmount",
                table: "AgencyCommissionEntries",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "EndorsementId",
                table: "Payments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payments_AgencyId_EndorsementId",
                table: "Payments",
                columns: new[] { "AgencyId", "EndorsementId" });

            migrationBuilder.CreateIndex(
                name: "IX_Payments_EndorsementId",
                table: "Payments",
                column: "EndorsementId");

            migrationBuilder.AddForeignKey(
                name: "FK_Payments_Endorsements_EndorsementId",
                table: "Payments",
                column: "EndorsementId",
                principalTable: "Endorsements",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Payments_Endorsements_EndorsementId",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Payments_AgencyId_EndorsementId",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Payments_EndorsementId",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "EndorsementId",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ReleasedAmount",
                table: "AgencyCommissionEntries");
        }
    }
}

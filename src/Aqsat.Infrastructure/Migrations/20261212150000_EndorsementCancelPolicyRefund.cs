using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <summary>
    /// ابطال بیمه‌نامه: مبلغ برگشتیِ دستی و تاریخ پرداخت آن روی خود الحاقیه ثبت می‌شود.
    /// برای بیمه‌نامهٔ پرداخت‌شده (بدنه، مسئولیت و غیرثالث) ابطال با الحاقیهٔ کاهش حق‌بیمه ممکن
    /// نیست چون مبلغ کل نمی‌تواند کمتر از مبلغ وصول‌شده شود و نمی‌تواند صفر شود. این دو ستون
    /// روی ردیف‌های قبلی null می‌ماند. RLS دست نمی‌خورد.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261212150000_EndorsementCancelPolicyRefund")]
    public partial class EndorsementCancelPolicyRefund : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "RefundAmount",
                table: "Endorsements",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "RefundPaidOn",
                table: "Endorsements",
                type: "date",
                nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "RefundPaidOn", table: "Endorsements");
            migrationBuilder.DropColumn(name: "RefundAmount", table: "Endorsements");
        }
    }
}

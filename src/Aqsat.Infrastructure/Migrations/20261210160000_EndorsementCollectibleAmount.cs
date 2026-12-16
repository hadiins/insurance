using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <summary>
    /// مبلغ قابل دریافت هر الحاقیه (حق بیمه + کارمزد + عوارض + تغییر مالیات). گردش قبلی این ستون
    /// را جا انداخته بود و بدون آن ماندهٔ هر الحاقیهٔ نقدی قابل محاسبه نیست. برای ردیف‌های قبلی
    /// عمداً null می‌ماند، چون مبلغ مالیاتِ آن زمان از دادهٔ فعلی بازسازی‌شدنی نیست؛ گزارش
    /// «الحاقیه‌های نقدی» همین ردیف‌ها را به‌عنوان «مبلغ قابل دریافت ثبت نشده» فهرست می‌کند تا
    /// هیچ عددی حدس زده نشود.
    ///
    /// صفت‌های [DbContext]/[Migration] عمداً در همین فایل هستند (به‌جای فایل Designer جداگانه):
    /// EF برای کشف مهاجرت فقط به همین دو صفت نیاز دارد و کپی ۶۰۰۰ خطی snapshot مدل، فقط یک
    /// نسخهٔ دیگر برای همگام نگه‌داشتن بود.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261210160000_EndorsementCollectibleAmount")]
    public partial class EndorsementCollectibleAmount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "CollectibleAmount",
                table: "Endorsements",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CollectibleAmount",
                table: "Endorsements");
        }
    }
}

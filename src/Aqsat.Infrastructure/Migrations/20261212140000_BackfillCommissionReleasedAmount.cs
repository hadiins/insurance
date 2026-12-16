using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aqsat.Infrastructure.Migrations
{
    /// <summary>
    /// اصلاح دادهٔ ردیف‌های قدیمی پورسانت نمایندگی.
    ///
    /// مهاجرت 20261212100000 ستون ReleasedAmount را با پیش‌فرض ۰ اضافه کرد تا ردیف‌های موجود تغییر
    /// نکنند؛ ولی ردیف‌هایی که پیش از این ستون «آزاد» شده بودند عدد ۰ گرفتند. نتیجه: پورسانت ثبت‌شده
    /// از پورسانت قابل پرداخت جدا می‌شد و پورسانت و گزارش‌ها کم‌تر از واقع نشان می‌دادند.
    ///
    /// قاعدهٔ بازسازی همان قاعدهٔ جاری است و فقط ردیف‌های آزادشده (Payable/Paid) را پر می‌کند، چون
    /// Pending یعنی هنوز پولی وصول نشده و Forfeited یعنی سهم از دست رفته — هر دو باید صفر بمانند:
    ///
    /// ۱) سهم هر قسط که خود قسط تسویه شده است → مبلغ کامل سهم.
    /// ۲) سهم پیش‌پرداخت بیمه‌نامهٔ اقساطی که پیش‌پرداخت ثبت‌شده دارد → مبلغ کامل سهم.
    /// ۳) سهم «کل بیمه‌نامه» بیمه‌نامهٔ نقدی → به نسبت مبلغ وصول‌شده به مبلغ کل، با گردکردن نیم‌به‌بالا
    ///    (همان MidpointRounding.AwayFromZero؛ ROUND در SQL Server همین رفتار را دارد) و هرگز بیشتر
    ///    از مبلغ سهم.
    ///
    /// RLS: جدول‌های پولی با AgencyAccessPolicy محافظت می‌شوند و هر خواندن/نوشتن فقط وقتی دیده می‌شود
    /// که اتصال، شناسهٔ نمایندگی را در SESSION_CONTEXT داشته باشد؛ اتصال مهاجرت چنین چیزی ندارد. پس
    /// به‌جای خاموش‌کردن سیاست، روی سازمان‌ها (تنها جدولی که بیرون از این سیاست است) می‌چرخیم و برای هر
    /// نمایندگی همان شناسه را در SESSION_CONTEXT می‌گذاریم و به ردیف‌های همان نمایندگی محدود می‌مانیم.
    /// سیاست هیچ‌وقت خاموش نمی‌شود و حتی اگر مهاجرت وسط کار خطا بدهد، هیچ پنجرهٔ بی‌محافظی وجود ندارد؛
    /// در مسیر خطا هم SESSION_CONTEXT پاک می‌شود تا روی اتصال استخری باقی نماند.
    ///
    /// وضعیت (Status) عوض نمی‌شود: هر ردیفی که این‌جا پر می‌شود از قبل Payable یا Paid بوده است، پس
    /// فقط عدد پولی که کم بود نوشته می‌شود. Down عمداً کاری نمی‌کند؛ مقدارهای صفر قبلی از دادهٔ فعلی
    /// بازسازی‌شدنی نیستند و پاک‌کردن این ستون یعنی از دست دادن همین اطلاعات.
    ///
    /// صفت‌های [DbContext]/[Migration] مثل دو مهاجرت قبلی داخل خود فایل هستند تا نیازی به snapshot
    /// تازه نباشد (مدل تغییری نکرده است).
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261212140000_BackfillCommissionReleasedAmount")]
    public partial class BackfillCommissionReleasedAmount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                SET NOCOUNT ON;

                DECLARE @agency uniqueidentifier;

                -- Organizations is the one identity table outside AgencyAccessPolicy, so this list is
                -- complete even though the connection carries no agency context yet.
                DECLARE agencies CURSOR LOCAL FAST_FORWARD FOR
                    SELECT Id FROM Organizations WHERE IsDeleted = 0;

                BEGIN TRY
                OPEN agencies;
                FETCH NEXT FROM agencies INTO @agency;

                WHILE @@FETCH_STATUS = 0
                BEGIN
                    -- Scoping the session to one agency makes the very row it may touch visible, and
                    -- every statement below is also filtered by AgencyId so nothing crosses tenants.
                    EXEC sys.sp_set_session_context @key = N'AgencyId', @value = @agency;

                    -- ۱) سهم اقساط تسویه‌شده.
                    UPDATE e
                    SET e.ReleasedAmount = e.Amount
                    FROM AgencyCommissionEntries e
                    INNER JOIN Installments i ON i.Id = e.InstallmentId
                    WHERE e.AgencyId = @agency
                      AND e.IsDeleted = 0
                      AND i.IsDeleted = 0
                      AND e.IsFullPolicySlice = 0
                      AND e.ReleasedAmount = 0
                      AND e.Amount > 0
                      AND e.Status IN (2, 3)
                      AND i.Status = 3;

                    -- ۲) سهم پیش‌پرداخت بیمه‌نامهٔ اقساطی.
                    UPDATE e
                    SET e.ReleasedAmount = e.Amount
                    FROM AgencyCommissionEntries e
                    WHERE e.AgencyId = @agency
                      AND e.IsDeleted = 0
                      AND e.InstallmentId IS NULL
                      AND e.IsFullPolicySlice = 0
                      AND e.ReleasedAmount = 0
                      AND e.Amount > 0
                      AND e.Status IN (2, 3)
                      AND EXISTS (
                          SELECT 1 FROM Payments p
                          WHERE p.AgencyId = @agency
                            AND p.InstallmentIdHint = e.PolicyId
                            AND p.IsDeleted = 0
                            AND p.Method = N'پیش‌پرداخت');

                    -- ۳) سهم کل بیمه‌نامهٔ نقدی: نسبتی از مبلغ وصول‌شده.
                    UPDATE e
                    SET e.ReleasedAmount = CASE
                            WHEN p.NetPremium + p.Levies + p.ServiceFee + p.VatAmount <= 0 THEN 0
                            WHEN c.Collected <= 0 THEN 0
                            WHEN c.Collected >= p.NetPremium + p.Levies + p.ServiceFee + p.VatAmount
                                THEN e.Amount
                            ELSE ROUND(
                                e.Amount * c.Collected / (p.NetPremium + p.Levies + p.ServiceFee + p.VatAmount),
                                0)
                        END
                    FROM AgencyCommissionEntries e
                    INNER JOIN Policies p ON p.Id = e.PolicyId
                    CROSS APPLY (
                        SELECT COALESCE(SUM(pay.Amount), 0) AS Collected
                        FROM Payments pay
                        WHERE pay.AgencyId = @agency
                          AND pay.InstallmentIdHint = e.PolicyId
                          AND pay.IsDeleted = 0) c
                    WHERE e.AgencyId = @agency
                      AND e.IsDeleted = 0
                      AND e.IsFullPolicySlice = 1
                      AND p.IsDeleted = 0
                      AND p.IsInstallment = 0
                      AND e.ReleasedAmount = 0
                      AND e.Amount > 0
                      AND e.Status IN (2, 3);

                    FETCH NEXT FROM agencies INTO @agency;
                END

                CLOSE agencies;
                DEALLOCATE agencies;
                END TRY
                BEGIN CATCH
                    -- Even on failure the pooled connection must not keep the last agency id: clear it
                    -- before the error leaves the migration.
                    IF CURSOR_STATUS('local', 'agencies') >= 0
                    BEGIN
                        CLOSE agencies;
                        DEALLOCATE agencies;
                    END

                    EXEC sys.sp_set_session_context @key = N'AgencyId', @value = NULL;
                    THROW;
                END CATCH

                -- Leave nothing behind on the migration's connection.
                EXEC sys.sp_set_session_context @key = N'AgencyId', @value = NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A data repair, not a schema change: the previous zeros are not reconstructible from the
            // current data, and writing them back would only hide the money that is payable.
        }
    }
}

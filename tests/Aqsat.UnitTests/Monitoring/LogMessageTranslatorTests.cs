using Aqsat.Infrastructure.Monitoring;

namespace Aqsat.UnitTests.Monitoring;

public class LogMessageTranslatorTests
{
    private const string Stack =
        "System.ArgumentOutOfRangeException: The added or subtracted value results in an un-representable DateTime. (Parameter 'value')\n" +
        "   at System.DateTime.ThrowDateArithmetic(Int32 param)\n" +
        "   at Aqsat.Infrastructure.Monitoring.SerilogTailReader.Tail(String directory, Int32 limit) in D:\\app\\src\\SerilogTailReader.cs:line 82";

    [Fact]
    public void Unhandled_request_exception_gets_persian_title_request_path_and_source_location()
    {
        var result = LogMessageTranslator.Translate("Unhandled exception on GET /api/monitoring/logs", Stack);

        Assert.Equal("خطای مدیریت‌نشده در درخواست GET به مسیر /api/monitoring/logs", result.TitleFa);
        Assert.Equal("درخواست HTTP", result.CategoryFa);
        Assert.Contains("/api/monitoring/logs", result.WhereFa);
        Assert.Contains("SerilogTailReader.cs:82 — Tail", result.WhereFa);
    }

    [Fact]
    public void Generic_request_exception_takes_location_from_stack_frame()
    {
        var result = LogMessageTranslator.Translate(
            "An unhandled exception has occurred while executing the request.", Stack);

        Assert.Equal("خطای مدیریت‌نشده هنگام پردازش درخواست", result.TitleFa);
        Assert.Equal("SerilogTailReader.cs:82 — Tail", result.WhereFa);
    }

    [Fact]
    public void Exception_type_names_are_translated_to_persian()
    {
        var byType = new (string Message, string Expected)[]
        {
            ("System.ArgumentOutOfRangeException: bad", "مقدار خارج از محدودهٔ مجاز"),
            ("System.NullReferenceException: x", "ارجاع به مقداری که مقدار ندارد (null)"),
            ("Microsoft.Data.SqlClient.SqlException: timeout", "خطای SQL Server"),
            ("My.CustomFailureException: x", "خطای CustomFailureException"),
        };

        foreach (var (message, expected) in byType)
        {
            var result = LogMessageTranslator.Translate(message, null);
            Assert.Equal(expected, result.TitleFa);
            Assert.Equal("استثنا و خطای برنامه", result.CategoryFa);
        }
    }

    [Fact]
    public void Entity_framework_model_warnings_are_translated_with_entity_names()
    {
        var decimalWarning = LogMessageTranslator.Translate(
            "No store type was specified for the decimal property 'Amount' on entity type 'Installment'.", null);
        Assert.Equal("مدل داده EF Core", decimalWarning.CategoryFa);
        Assert.Contains("Amount", decimalWarning.TitleFa);
        Assert.Contains("Installment", decimalWarning.TitleFa);
        Assert.Contains("Installment.Amount", decimalWarning.WhereFa);

        var filterWarning = LogMessageTranslator.Translate(
            "Entity 'Agency' has a global query filter defined and is the required end of a relationship with the entity 'Policy'.", null);
        Assert.Contains("Agency", filterWarning.TitleFa);
        Assert.Contains("Policy", filterWarning.TitleFa);

        var orderByWarning = LogMessageTranslator.Translate(
            "The query uses the 'First' operator without 'OrderBy' and filter operators, so it will return the first row it happens to get.", null);
        Assert.Contains("First", orderByWarning.TitleFa);
        Assert.Contains("OrderBy", orderByWarning.TitleFa);
    }

    [Fact]
    public void Data_protection_and_https_warnings_are_explained_in_persian()
    {
        Assert.Equal("پیکربندی سرور",
            LogMessageTranslator.Translate("Failed to determine the https port for redirect.", null).CategoryFa);
        Assert.Contains("DataProtection",
            LogMessageTranslator.Translate("Using an in-memory repository. Keys will not be persisted to storage.", null).WhereFa);
        Assert.Contains("رمزگذار XML",
            LogMessageTranslator.Translate("No XML encryptor configured. Key {id} may be persisted to storage in unencrypted form.", null).TitleFa);
    }

    [Fact]
    public void Persian_messages_pass_through_and_unknown_english_messages_stay_untranslated()
    {
        var persian = LogMessageTranslator.Translate("درگاه پرداخت آزمایشی فعال است", null);
        Assert.Equal("درگاه پرداخت آزمایشی فعال است", persian.TitleFa);
        Assert.Equal("پیام فارسی سامانه", persian.CategoryFa);

        var unknown = LogMessageTranslator.Translate("Some brand new framework message", null);
        Assert.Null(unknown.TitleFa);
        Assert.Equal("سایر پیام‌های فنی", unknown.CategoryFa);
    }
}

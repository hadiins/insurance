using System.Text.RegularExpressions;

namespace Aqsat.Infrastructure.Monitoring;

public sealed record TranslatedLog(string? TitleFa, string? CategoryFa, string? WhereFa);

/// <summary>
/// Turns raw Serilog messages (English framework noise and exception types) into a short Persian
/// description ("what happened") plus a location ("where"), so the owner can scan the log page
/// without decoding stack traces. Never throws and never hides the raw message — callers show
/// TitleFa/WhereFa alongside the original.
/// </summary>
public sealed partial class LogMessageTranslator
{
    private const string UnhandledRequestCategory = "درخواست HTTP";

    private static readonly Dictionary<string, string> Exceptions = new(StringComparer.Ordinal)
    {
        ["ArgumentOutOfRangeException"] = "مقدار خارج از محدودهٔ مجاز",
        ["ArgumentNullException"] = "مقدار ورودی خالی (null) است",
        ["ArgumentException"] = "مقدار ورودی نامعتبر است",
        ["NullReferenceException"] = "ارجاع به مقداری که مقدار ندارد (null)",
        ["InvalidOperationException"] = "عملیات در وضعیت فعلی مجاز نیست",
        ["KeyNotFoundException"] = "کلید موردنظر پیدا نشد",
        ["UnauthorizedAccessException"] = "دسترسی غیرمجاز",
        ["TimeoutException"] = "مهلت عملیات به پایان رسید",
        ["TaskCanceledException"] = "عملیات لغو شد یا مهلت آن تمام شد",
        ["OperationCanceledException"] = "عملیات لغو شد",
        ["DbUpdateException"] = "ذخیرهسازی در پایگاه‌داده ناموفق بود",
        ["DbUpdateConcurrencyException"] = "تعارض همزمانی هنگام ذخیره در پایگاه‌داده",
        ["SqlException"] = "خطای SQL Server",
        ["FormatException"] = "قالب داده نامعتبر است",
        ["OverflowException"] = "سرریز عددی",
        ["DivideByZeroException"] = "تقسیم بر صفر",
        ["OutOfMemoryException"] = "کمبود حافظه",
        ["HttpRequestException"] = "خطا در ارتباط با سرویس بیرونی",
        ["JsonException"] = "خطا در خواندن یا نوشتن JSON",
        ["IOException"] = "خطای ورودی/خروجی فایل",
        ["FileNotFoundException"] = "فایل موردنظر پیدا نشد",
        ["DirectoryNotFoundException"] = "پوشهٔ موردنظر پیدا نشد",
        ["NotSupportedException"] = "این عملیات پشتیبانی نمی‌شود",
    };

    [GeneratedRegex(
        @"^\s*at\s+(?<method>[^\r\n]+?)\s+in\s+(?<file>.+?):line\s+(?<line>\d+)",
        RegexOptions.Multiline)]
    private static partial Regex StackLocation();

    [GeneratedRegex(@"^(?<type>(?:[\w]+\.)*\w*(?:Exception|Error)):\s*(?<rest>.*)$")]
    private static partial Regex ExceptionLine();

    [GeneratedRegex(@"^Unhandled exception on (?<method>[A-Z]+) (?<path>\S+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex UnhandledOnRequest();

    [GeneratedRegex(@"^An unhandled exception has occurred while executing the request\.?$")]
    private static partial Regex UnhandledDuringRequest();

    [GeneratedRegex(@"^Entity '(?<owner>\w+)' has a global query filter defined and is the required end of a relationship with the entity '(?<other>\w+)'")]
    private static partial Regex GlobalQueryFilter();

    [GeneratedRegex(@"^No store type was specified for the decimal property '(?<prop>\w+)' on entity type '(?<entity>\w+)'")]
    private static partial Regex MissingDecimalType();

    [GeneratedRegex(@"^The '(?<type>[\w.]+)' property '(?<prop>\w+)' on entity type '(?<entity>\w+)' is configured with a database-generated default, but has no configured sentinel value")]
    private static partial Regex MissingSentinel();

    [GeneratedRegex(@"^Savepoints are disabled because Multiple Active Result Sets \(MARS\) is enabled")]
    private static partial Regex MarsSavepoints();

    [GeneratedRegex(@"^The query uses the '(?<op>[^']+)'(?:/'(?<op2>[^']+)')? operator without 'OrderBy'")]
    private static partial Regex FirstWithoutOrderBy();

    [GeneratedRegex(@"^Failed to determine the https port for redirect")]
    private static partial Regex HttpsPort();

    [GeneratedRegex(@"^Using an in-memory repository")]
    private static partial Regex InMemoryRepository();

    [GeneratedRegex(@"^Neither user profile nor HKLM registry available")]
    private static partial Regex EphemeralKeys();

    [GeneratedRegex(@"^No XML encryptor configured")]
    private static partial Regex NoXmlEncryptor();

    [GeneratedRegex(@"^Server (?<id>\S+) (?:successfully reported itself as stopped|has been stopped in total)")]
    private static partial Regex HangfireStopped();

    [GeneratedRegex(@"^Request (?:starting|finished) HTTP/[\d.]+ (?<method>[A-Z]+) (?<path>\S+)")]
    private static partial Regex RequestLine();

    [GeneratedRegex(@"^[\u0600-\u06FF]")]
    private static partial Regex StartsWithPersian();

    public static TranslatedLog Translate(string message, string? detail)
    {
        var text = message.Trim();
        var location = ExtractLocation(detail);

        if (StartsWithPersian().IsMatch(text))
        {
            return new TranslatedLog(text, "پیام فارسی سامانه", location);
        }

        Match match;
        if ((match = UnhandledOnRequest().Match(text)).Success)
        {
            var path = match.Groups["path"].Value;
            return new TranslatedLog(
                $"خطای مدیریت‌نشده در درخواست {match.Groups["method"].Value} به مسیر {path}",
                UnhandledRequestCategory,
                Join($"مسیر {path}", location));
        }

        if (UnhandledDuringRequest().IsMatch(text))
        {
            return new TranslatedLog(
                "خطای مدیریت‌نشده هنگام پردازش درخواست",
                UnhandledRequestCategory,
                location);
        }

        if ((match = GlobalQueryFilter().Match(text)).Success)
        {
            var owner = match.Groups["owner"].Value;
            var other = match.Groups["other"].Value;
            return new TranslatedLog(
                $"هشدار مدل داده: برای «{owner}» فیلتر سراسری (AgencyId) تعریف شده ولی سرِ اجباری رابطه با «{other}» است",
                "مدل داده EF Core",
                Join($"مدل داده: {owner} ← {other}", location));
        }

        if ((match = MissingDecimalType().Match(text)).Success)
        {
            var entity = match.Groups["entity"].Value;
            var prop = match.Groups["prop"].Value;
            return new TranslatedLog(
                $"ویژگی اعشاری «{prop}» در موجودیت «{entity}» نوع ستون SQL Server ندارد؛ احتمال بریدن رقم اعشار وجود دارد",
                "مدل داده EF Core",
                Join($"OnModelCreating — {entity}.{prop}", location));
        }

        if ((match = MissingSentinel().Match(text)).Success)
        {
            var entity = match.Groups["entity"].Value;
            var prop = match.Groups["prop"].Value;
            return new TranslatedLog(
                $"ویژگی «{prop}» ({match.Groups["type"].Value}) در موجودیت «{entity}» مقدار پیش‌فرض تولیدی پایگاه‌داده دارد ولی مقدار سنتینل (تشخیص تغییر) ندارد",
                "مدل داده EF Core",
                Join($"OnModelCreating — {entity}.{prop}", location));
        }

        if (MarsSavepoints().IsMatch(text))
        {
            return new TranslatedLog(
                "نقاط ذخیره (Savepoint) به‌خاطر فعال بودن MultipleActiveResultSets در رشته اتصال غیرفعال است",
                "پایگاه‌داده و EF Core",
                Join("رشته اتصال پایگاه‌داده (appsettings)", location));
        }

        if ((match = FirstWithoutOrderBy().Match(text)).Success)
        {
            var ops = match.Groups["op2"].Success
                ? $"{match.Groups["op"].Value}/{match.Groups["op2"].Value}"
                : match.Groups["op"].Value;
            return new TranslatedLog(
                $"کوئری از عملگر «{ops}» بدون OrderBy استفاده کرده؛ ترتیب نتیجه نامعین است",
                "پایگاه‌داده و EF Core",
                Join("کوئری EF Core (LINQ)", location));
        }

        if (HttpsPort().IsMatch(text))
        {
            return new TranslatedLog(
                "پورت HTTPS برای تغییر مسیر (redirect) مشخص نشد",
                "پیکربندی سرور",
                Join("HTTPS Redirection / Kestrel", location));
        }

        if (InMemoryRepository().IsMatch(text))
        {
            return new TranslatedLog(
                "کلیدهای محافظت داده (DataProtection) در حافظه نگهداری می‌شوند و با ری‌استارت از بین می‌روند",
                "پیکربندی سرور",
                Join("DataProtection", location));
        }

        if (EphemeralKeys().IsMatch(text))
        {
            return new TranslatedLog(
                "پروفایل کاربر یا رجیستری در دسترس نیست؛ کلید محافظت داده به‌صورت موقت ساخته می‌شود",
                "پیکربندی سرور",
                Join("DataProtection", location));
        }

        if (NoXmlEncryptor().IsMatch(text))
        {
            return new TranslatedLog(
                "رمزگذار XML پیکربندی نشده؛ کلید محافظت داده بدون رمزنگاری ذخیره می‌شود",
                "پیکربندی سرور",
                Join("DataProtection", location));
        }

        if ((match = HangfireStopped().Match(text)).Success)
        {
            return new TranslatedLog(
                $"سرور Hangfire «{match.Groups["id"].Value}» متوقف شد",
                "Hangfire (کارهای زمان‌بندی‌شده)",
                Join("Hangfire Server", location));
        }

        if ((match = RequestLine().Match(text)).Success)
        {
            var path = match.Groups["path"].Value;
            var method = match.Groups["method"].Value;
            var verb = text.StartsWith("Request starting", StringComparison.OrdinalIgnoreCase) ? "شروع" : "پایان";
            return new TranslatedLog(
                $"{verb} درخواست {method} {path}",
                UnhandledRequestCategory,
                Join($"مسیر {path}", location));
        }

        if ((match = ExceptionLine().Match(text)).Success)
        {
            var type = match.Groups["type"].Value;
            var shortType = type[(type.LastIndexOf('.') + 1)..];
            var title = Exceptions.TryGetValue(shortType, out var fa)
                ? fa
                : $"خطای {shortType}";
            return new TranslatedLog(title, "استثنا و خطای برنامه", location);
        }

        return new TranslatedLog(null, "سایر پیام‌های فنی", location);
    }

    private static string? ExtractLocation(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return null;
        }

        var match = StackLocation().Match(detail);
        if (!match.Success)
        {
            return null;
        }

        var file = match.Groups["file"].Value.Trim();
        var slash = file.LastIndexOfAny(['/', '\\']);
        var fileName = slash >= 0 ? file[(slash + 1)..] : file;
        var method = match.Groups["method"].Value.Trim();
        var paren = method.IndexOf('(');
        if (paren > 0)
        {
            method = method[..paren];
        }

        var lastDot = method.LastIndexOf('.');
        var shortMethod = lastDot > 0 ? method[(lastDot + 1)..] : method;
        return $"{fileName}:{match.Groups["line"].Value} — {shortMethod}";
    }

    private static string? Join(string? where, string? location)
    {
        if (string.IsNullOrEmpty(where))
        {
            return location;
        }

        return string.IsNullOrEmpty(location) ? where : $"{where}؛ {location}";
    }
}

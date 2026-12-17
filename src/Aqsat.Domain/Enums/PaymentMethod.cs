using System.Text.Json.Serialization;

namespace Aqsat.Domain.Enums;

/// <summary>The frontend sends this as a JSON string ("Cash"/"BankTransfer"/"Cheque"), never a raw
/// number — [ApiController]'s default System.Text.Json config only accepts enums by their numeric
/// value unless told otherwise, so this converter is required, not cosmetic.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PaymentMethod : byte
{
    Cash = 1,
    BankTransfer = 2,
    Cheque = 3,

    /// <summary>The agency's own card terminal, wired directly to the insurer's account — the
    /// money never touches the agency's CashBox or BankAccount, so Payment.CashBoxId/BankAccountId
    /// stay null for this method. Which insurer it was is already known from the Policy.</summary>
    PosDirect = 4,

    /// <summary>The customer's portal down-payment payment through the agency's PSP — recorded
    /// automatically by PolicyVerificationService, never chosen by an operator in a receipt form.
    /// Like PosDirect, no CashBox or BankAccount is touched.</summary>
    Online = 5,
}

    /// <summary>Well-known values of Payment.Method (the free-text display column) that code keys
    /// on — defined once in Domain so controllers and services share the exact same string.</summary>
    public static class WellKnownPaymentMethods
    {
        /// <summary>The marker ReportsController's cash-basis P&amp;L filters on to recognize a
        /// down-payment Payment (which carries no PaymentAllocation rows).</summary>
        public const string DownPayment = "پیش‌پرداخت";

        /// <summary>An installment paid by the customer through the public /pay/{token} portal —
        /// recorded automatically by InstallmentPaymentLinkService, never chosen by an operator.</summary>
        public const string OnlineInstallment = "قسط (پورتال)";

        /// <summary>برگشت پول ابطال بیمه‌نامه: پرداخت خروجی واقعی (Amount منفی) که از صندوق/حساب
        /// بیمه‌نامهٔ لغوشده به مشتری برمی‌گردد. چون جهت جدا روی Payment نیست، این رشته و علامت
        /// منفی مبلغ شناسهٔ آن است؛ جمع‌های «وصول‌شده» باید آن را از جمع مثبت‌ها جدا حساب کنند.</summary>
        public const string CancellationRefund = "برگشت ابطال";

        /// <summary>برگشت وجه ابطال: پرداخت ورودی مثبت که هنگام «برگشت از ابطال» ثبت می‌شود و
        /// برگرداندنِ مبلغ برگشتی از سوی مشتری به همان صندوق/حساب است. مثل CancellationRefund یک
        /// شناسهٔ رفتاری است، نه دریافتی از مشتری؛ جمع‌های «وصول‌شده» باید آن را کنار بگذارند.</summary>
        public const string CancellationRefundReversal = "برگشت وجه ابطال";

        /// <summary>The only free-text Method values an operator's receipt form may send — one label
        /// per PaymentMethod choice. Reports group on this column, so a foreign/legacy client string
        /// would silently corrupt every method breakdown.</summary>
        public static readonly IReadOnlySet<string> OperatorMethodLabels =
            new HashSet<string>(["نقدی", "واریز بانکی", "چک", "پوز مستقیم بیمه‌گر"]);
    }

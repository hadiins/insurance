using Aqsat.Domain.Enums;

namespace Aqsat.Api.Contracts;

/// <summary>ثبت الحاقیه — the form posts exactly the deltas it previewed. EndorsementNo is optional:
/// null means "use the server's `{policyNumber}/{nn}` suggestion". AffectsInstallments is explicit
/// rather than inferred so the request can never silently mean something the operator did not see
/// in the preview.
/// For <see cref="Aqsat.Application.Endorsements.EndorsementTypes.CancelPolicy"/> the three money
/// deltas are ignored (server validates they are zero) and <see cref="RefundAmount"/> carries the
/// insurer-approved refund the operator enters by hand;
/// <see cref="RefundPaidOn"/> carries the date the cash actually left the agency, so the refund file
/// is verifiable outside the endorsement document.</summary>
public sealed record CreateEndorsementRequest(
    string Type,
    DateOnly IssueDate,
    string? EndorsementNo,
    decimal PremiumDelta,
    decimal ServiceFeeDelta,
    decimal LeviesDelta,
    bool AffectsInstallments,
    string? Description,
    /// <summary>The policy rowversion the form loaded; base64. Null skips the optimistic check for
    /// callers that genuinely do not have one.</summary>
    string? RowVersion = null,
    /// <summary>CancelPolicy only: مبلغ برگشتی به مشتری از بیمه‌نامهٔ پرداخت‌شده، که بیمه‌گر تأیید
    /// کرده و اپراتور دستی وارد می‌کند. صفر مجاز است (پوشش تمام شده یا پولی برای برگشت
    /// نیست) و در آن صورت هیچ پرداخت خروجی ساخته نمی‌شود. برای بقیهٔ انواع null است.</summary>
    decimal? RefundAmount = null,
    /// <summary>CancelPolicy only: تاریخ پرداخت برگشتی به مشتری. برای بقیهٔ انواع نادیده گرفته
    /// می‌شود.</summary>
    DateOnly? RefundPaidOn = null,
    /// <summary>CancelPolicy only: نوع برگشت پول — "Cash" یا "BankTransfer". پیش‌فرض Cash.</summary>
    string? RefundMethodType = null,
    /// <summary>CancelPolicy only: صندوقی که برگشت از آن پرداخت می‌شود (برای Cash).</summary>
    Guid? RefundCashBoxId = null,
    /// <summary>CancelPolicy only: حساب بانکی که برگشت از آن پرداخت می‌شود (برای BankTransfer).</summary>
    Guid? RefundBankAccountId = null,
    /// <summary>CancelPolicy only: شمارهٔ مرجع برگشت (رسید/حواله).</summary>
    string? RefundReferenceNo = null);

public sealed record EndorsementPolicyMoneyDto(
    decimal NetPremium, decimal ServiceFee, decimal Levies, decimal VatAmount, decimal TotalReceivable);

public sealed record EndorsementInstallmentChangeDto(
    Guid Id, int SeqNo, decimal AmountBefore, decimal AmountAfter, decimal PaidAmount, string StatusAfter);

/// <summary>Agency <see cref="AgencyReleasedTotal"/> is the part of <see cref="AgencyTotal"/> that
/// collections have made payable — commission follows the money, so the two figures differ until the
/// policy is fully collected. The form shows both so "recorded" is never read as "payable".</summary>
public sealed record EndorsementCommissionTotalsDto(
    decimal MarketerTotal, decimal AgencyTotal, decimal AgencyReleasedTotal = 0m);

/// <summary>
/// دریافت مبلغ الحاقیه (یا ماندهٔ بیمه‌نامهٔ نقدی) — method/cashbox fields mirror every other receipt
/// endpoint. <see cref="EndorsementId"/> links the receipt to the document it settles, which is what
/// makes the document's receivable cap a stored fact instead of a date-based guess; null records an
/// ordinary receipt against the policy's own remaining balance.
/// </summary>
public sealed record ReceiveEndorsementPaymentRequest(
    decimal Amount,
    DateOnly PaidOn,
    [System.ComponentModel.DataAnnotations.MaxLength(30)] string Method,
    [System.ComponentModel.DataAnnotations.MaxLength(60)] string? ReferenceNo = null,
    Guid? EndorsementId = null,
    PaymentMethod? MethodType = null,
    Guid? CashBoxId = null,
    Guid? BankAccountId = null,
    ChequeDetailsRequest? Cheque = null,
    Guid? ClientRequestId = null);

/// <summary>After-the-fact numbers the receipt form shows: what is still owed on the policy and on
/// the endorsement, plus the commission this receipt released — no second round-trip needed.</summary>
/// <summary>One endorsement that still owes money — the row the «اعلان‌ها» page shows so a cash
/// policy made debtor by an endorsement is not invisible until someone opens the audit report.
/// <see cref="Remaining"/> is what the document still owes; <see cref="PolicyOutstanding"/> is the
/// second cap the receipt form applies. Both are computed the same way the receipt endpoint checks
/// them, so the panel can never offer an amount the server will refuse.</summary>
public sealed record UnpaidEndorsementDto(
    Guid PolicyId,
    string PolicyNumber,
    string CustomerFullName,
    Guid EndorsementId,
    string EndorsementNo,
    DateOnly IssueDate,
    decimal Collectible,
    decimal Collected,
    decimal Remaining,
    decimal PolicyOutstanding);

public sealed record ReceiveEndorsementPaymentResultDto(
    Guid PaymentId,
    decimal Amount,
    decimal PolicyRemaining,
    decimal? EndorsementRemaining,
    decimal ReleasedCommission);

/// <summary>Preview and saved result share one shape so the form's numbers and the ledger can never
/// drift: the preview is the exact plan the save will execute, with Id empty.
/// For <see cref="Aqsat.Application.Endorsements.EndorsementTypes.CancelPolicy"/> the before/after
/// money is the policy's unchanged money (the refund is tracked on its own rows, see
/// <see cref="EndorsementResultDto"/>), <see cref="Collected"/> carries money taken from the customer
/// so far, and the CancelPolicy-specific fields carry the refund total/tracking.</summary>
public sealed record EndorsementResultDto(
    Guid Id,
    string EndorsementNo,
    string Type,
    DateOnly IssueDate,
    decimal PremiumDelta,
    decimal ServiceFeeDelta,
    decimal LeviesDelta,
    string Description,
    EndorsementPolicyMoneyDto Before,
    EndorsementPolicyMoneyDto After,
    IReadOnlyList<EndorsementInstallmentChangeDto> Installments,
    EndorsementCommissionTotalsDto CommissionBefore,
    EndorsementCommissionTotalsDto CommissionAfter,
    IReadOnlyList<string> Warnings,
    /// <summary>CancelPolicy only: مبلغ برگشتی دستی. Zero for every other type.</summary>
    decimal RefundAmount = 0m,
    /// <summary>CancelPolicy cash policy only: وصول‌شده از مشتری تا صدور. Zero otherwise.</summary>
    decimal Collected = 0m,
    /// <summary>CancelPolicy only: پیشنهاد سیستم برای مبلغ برگشتی بر اساس مدت سپری‌شدهٔ پوشش
    /// (حق‌بیمهٔ سهم مدت سپری‌شده کسر می‌شود و باقیِ بخش استفاده‌نشده، تا سقف وصول‌شده،
    /// پیشنهاد می‌شود). فقط راهنمای فرم است؛ مبلغ ذخیره‌شده همیشه مبلغ نهایی اپراتور است.</summary>
    decimal SuggestedRefund = 0m,
    /// <summary>CancelPolicy only: تعداد ماه کامل شمسی سپری‌شده از شروع پوشش تا تاریخ ابطال.</summary>
    int ElapsedMonths = 0,
    /// <summary>CancelPolicy only: کل مدت پوشش به ماه کامل شمسی.</summary>
    int TotalMonths = 0,
    /// <summary>CancelPolicy only: سهم حق‌بیمهٔ مدت سپری‌شده بر اساس پیشنهاد سیستم.</summary>
    decimal ElapsedPremium = 0m,
    /// <summary>CancelPolicy only: بدهی مشتری پس از ابطال — سهم مدت سپری‌شده منهای پول وصول‌شده،
    /// که به‌عنوان مطالبهٔ باز در پروندهٔ مشتری ثبت می‌شود.</summary>
    decimal ReceivableDebt = 0m);

/// <summary>فیش اطلاعاتی پیش از ابطال بیمه‌نامه: آیا ابطال مستقیم (بدون پرداخت) ممکن است و
/// اگر مشتری بدهکار شود چقدر. ورودی فرم ابطال تا کاربر نتیجه را پیش از تأیید ببیند.</summary>
public sealed record CancelPreviewDto(
    bool CanCancelDirectly,
    string? Blocker,
    decimal Collected,
    int ElapsedMonths,
    int TotalMonths,
    decimal ElapsedPremium,
    decimal ReceivableDebt);

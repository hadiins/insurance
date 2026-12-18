using Aqsat.Domain.Enums;

namespace Aqsat.Domain;

/// <summary>
/// Operational parameters per agency — never hard-coded constants (CLAUDE.md). 1:1 extension of
/// Organization, keyed directly on OrganizationId rather than the Entity Id/BizId pattern.
/// </summary>
public class OrgSettings
{
    public Guid OrganizationId { get; set; }
    public Organization Organization { get; set; } = default!;

    public int SettlementDeadlineDays { get; set; } = 3;

    /// <summary>«مهلت واریز به بیمهگر» — money collected from a customer is due to the insurer this
    /// many days after collection; drives the per-insurer «سررسید بعدی».</summary>
    public int InsurerRemittanceDays { get; set; } = 7;
    public LockScope LockScope { get; set; } = LockScope.Full;
    public DueDateRule DueDateRule { get; set; } = DueDateRule.StartPlusNMonthsSameDay;
    public bool ShiftOnHoliday { get; set; } = true;
    public int MaxInstallments { get; set; } = 9;
    public string ReminderDaysBefore { get; set; } = "7,3,0";

    /// <summary>Marketer SMS digest cadence in days (overdue count + payable commission). 0 = off,
    /// the default, so no agency pays for marketer SMS it did not opt into.</summary>
    public int MarketerDigestIntervalDays { get; set; }

    /// <summary>Two-step login for this agency's users: an SMS code after the password, with a
    /// 30-day trusted device. Off by default; each agency opts in.</summary>
    public bool LoginTwoFactorEnabled { get; set; }
    public int MaxOpenTabs { get; set; } = 12;

    public decimal DefaultServiceFee { get; set; }
    public ServiceFeeMode ServiceFeeMode { get; set; } = ServiceFeeMode.Fixed;

    /// <summary>docs/PHASE-1-SPEC.md §3.6 — after this many days overdue, an installment's unpaid
    /// balance counts as "سوخت نکول" (default write-off) in the P&amp;L. Configurable per agency, not
    /// a hard-coded constant.</summary>
    public int DefaultWriteOffDays { get; set; } = 30;

    /// <summary>docs/PHASE-1-SPEC.md §2.9 — how many days before a policy's own EndDate the daily
    /// job auto-creates a RenewalWatch for it. Configurable per agency, not a hard-coded
    /// constant.</summary>
    public int RenewalAutoWatchLeadDays { get; set; } = 60;

    /// <summary>The agency's monthly collection target in TOMAN (rule 19: stored internally in
    /// toman). The Today dashboard divides it by the number of days in the current Jalali month to
    /// draw the daily goal line. Null = no goal configured — the UI then draws no goal bar at all
    /// rather than a fake zero target.</summary>
    public decimal? MonthlyCollectionGoal { get; set; }

    // ---- Customer portal & payment gateway (docs/CUSTOMER-PORTAL-SPEC.md §3) ----

    /// <summary>The gateway this agency's CUSTOMERS pay the down payment through (goes to the
    /// agency's own account — the inquiry fee's owner-side gateway is PlatformPaymentSettings).
    /// Mock = simulated, no real money moves; the safe default before any credential exists.</summary>
    public PaymentProvider PaymentProvider { get; set; } = PaymentProvider.Mock;

    /// <summary>The agency's own merchant credential at the PSP. Null/empty = real-gateway calls
    /// fail closed. Never returned in clear by the panel — masked like ApiIrSettings.ApiKey.</summary>
    public string? AgentMerchantId { get; set; }

    /// <summary>This agency's own api.ir key (its SMS panel credential). Null/empty = fall back to
    /// the platform-level ApiIrSettings key, so a fresh agency sends exactly like before this
    /// existed. Never returned in clear by the panel — masked like ApiIrSettings.ApiKey.</summary>
    public string? SmsApiKey { get; set; }

    // ---- بله (Bale) integration — owner decision 2026-12-17: per-agency bot, contact-share link
    // (no OTP layer; Contact.phone_number comes from Bale's own server and cannot be spoofed). ----

    /// <summary>Owner-controlled module gate (owner decision 2026-12-18) — the platform owner turns
    /// the بله module on per agency, like selling any other module; the agency's own BaleEnabled
    /// switch has no effect while this is false (UpdateBalePanel refuses to turn it on, and
    /// BaleClient refuses to resolve a token even if one is stored). Off by default so a fresh
    /// agency never gets a module it has not been sold. Unlike VerificationStartDate this is a
    /// plain bool with no "unset" state, so AgenciesManagementController.Update always writes it.</summary>
    public bool BaleModuleEnabled { get; set; }

    /// <summary>This agency's own بله bot token from @botfather. Null/empty = Bale is off for this
    /// agency; nothing falls back to a platform-level token (unlike SmsApiKey) because the webhook
    /// and every send are scoped to one agency's own bot. Never returned in clear by the panel —
    /// masked like SmsApiKey.</summary>
    public string? BaleBotToken { get; set; }

    /// <summary>The opaque path segment in this agency's webhook URL
    /// (/api/bale/webhook/{BaleWebhookToken}) — resolved to AgencyId via the RLS-exempt
    /// BaleWebhookTokenIndex, so the URL never carries the raw AgencyId. (Re)issued when the agency
    /// first enables Bale or explicitly rotates it; null until then.</summary>
    public string? BaleWebhookToken { get; set; }

    /// <summary>Master switch — the webhook refuses processing when false even if a token exists,
    /// same shape as CustomerPortalEnabled.</summary>
    public bool BaleEnabled { get; set; }

    /// <summary>How long a portal invitation link stays valid after the agent creates it.</summary>
    public int PortalInvitationTtlHours { get; set; } = 72;

    /// <summary>Rolling validity of a customer's installment-payment link (/pay/{token}): every
    /// reminder send refreshes ExpiresAtUtc to now + this many days. The 72-hour invitation TTL is
    /// wrong here — a reminder link must survive until the next reminder refreshes it.</summary>
    public int PaymentLinkTtlDays { get; set; } = 60;

    /// <summary>Master switch for this agency's customer portal — the link-issuing endpoint
    /// refuses when false, regardless of anything else.</summary>
    public bool CustomerPortalEnabled { get; set; }

    /// <summary>The installment-contract text the customer accepts on the portal before paying
    /// the down payment (owner decision 2026-09-01). Null/empty = the default Persian text
    /// (InstallmentContractDefaults.DefaultText); each agency may edit its own.</summary>
    public string? InstallmentContractText { get; set; }

    /// <summary>The agency manager's mobile — destructive operations (danger-zone data wipe)
    /// SMS their confirmation code here, never to whoever happens to be logged in (owner decision
    /// 2026-09-02). Null/empty = the danger-zone OTP flow refuses to start.</summary>
    public string? DangerZoneManagerMobile { get; set; }

    /// <summary>The date from which this agency's installment policies become subject to the
    /// issuance-verification chain (اعتبارسنجی). Set by the PLATFORM OWNER per agency (owner
    /// decision 2026-10-13), never by the agency itself — an agency that could move it forward
    /// would bypass verification (and credit consumption) for its newest, riskiest policies.
    ///
    /// An installment policy is treated as HISTORICAL (skips verification, consumes no credit)
    /// only when BOTH its IssueDate and StartDate are before this date (AND, not OR — a policy
    /// straddling the boundary is new). This lets an agency backfill policies it issued before
    /// onboarding (e.g. نمایندگی فراهانی's 940 pre-onboarding policies) without paying for
    /// verification it already did in the past, while every policy dated on/after this day runs
    /// the full chain.
    ///
    /// Null = the boundary is unset: every installment policy is subject to verification (the
    /// behavior before this column existed), so a fresh agency never silently skips the chain.
    /// Stored Gregorian (like every date in this system — see IranClock); the UI shows it Jalali.</summary>
    public DateOnly? VerificationStartDate { get; set; }

    public byte[] RowVersion { get; set; } = default!;
}

public static class InstallmentContractDefaults
{
    /// <summary>The fallback contract text shown on the portal when the agency has not written
    /// its own — describes rules, installment commitment and the 3-day settlement window.</summary>
    public const string DefaultText =
        """
        قرارداد فروش بیمه‌نامه به‌صورت اقساطی

        ۱. با پذیرش این قرارداد، بیمه‌گذار مبلغ کل بیمه‌نامه شامل حق بیمه و کارمزد خدمات را به‌صورت پیش‌پرداخت و اقساط ماهانه تأدیه می‌کند.
        ۲. تاریخ سررسید هر قسط، همان روز ماه صدور بیمه‌نامه است و پرداخت هر قسط در موعد آن الزامی است.
        ۳. در صورت تأخیر در پرداخت اقساط، نمایندگی مجاز است از ادامهٔ پوشش بیمه‌ای و صدور بیمه‌نامه‌های بعدی برای بیمه‌گذار خودداری کند.
        ۴. بیمه‌گذار تأیید می‌کند که اطلاعات ثبت‌شده در پرونده صحیح است و هرگونه تغییر را کتباً اطلاع خواهد داد.
        ۵. این قرارداد در چارچوب مقررات بیمه مرکزی جمهوری اسلامی ایران تنظیم شده است.
        """;
}

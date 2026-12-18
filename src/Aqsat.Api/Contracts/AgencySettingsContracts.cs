namespace Aqsat.Api.Contracts;

public sealed record AgencySettingsDto(
    string Code, string Name, string? City, string? InsurerName,
    int SettlementDeadlineDays, string LockScope, string DueDateRule, bool ShiftOnHoliday,
    int MaxInstallments, string ReminderDaysBefore, int MaxOpenTabs,
    decimal DefaultServiceFee, string ServiceFeeMode, int DefaultWriteOffDays, int RenewalAutoWatchLeadDays,
    /// <summary>docs/TASK-24-POLICY-NUMBER.md §4.3 — the code embedded in the official policy
    /// number. AgencyCodeLocked is true once at least one policy already exists.</summary>
    string? AgencyCode, bool AgencyCodeLocked,
    /// <summary>The installment-contract text the customer accepts on the portal — null means the
    /// system default is in effect.</summary>
    string? InstallmentContractText = null,
    /// <summary>The agency manager's mobile that danger-zone confirmation codes are SMS'd to.</summary>
    string? DangerZoneManagerMobile = null,
    /// <summary>The agency's monthly collection target in TOMAN. Null = no goal configured.</summary>
    decimal? MonthlyCollectionGoal = null,
    /// <summary>«مهلت واریز به بیمهگر» in days after collection.</summary>
    int InsurerRemittanceDays = 7,
    /// <summary>Marketer SMS digest cadence in days; 0 = off.</summary>
    int MarketerDigestIntervalDays = 0,
    /// <summary>Two-step SMS login for this agency's users.</summary>
    bool LoginTwoFactorEnabled = false);

/// <summary>docs/TASK-24-POLICY-NUMBER.md §4.3 — a dedicated endpoint, not a field on the general
/// settings PUT, since it carries its own service-layer lock rule.</summary>
public sealed record UpdateAgencyCodeRequest(string AgencyCode);

/// <summary>ConfirmCode must equal the agency's own Code — a "type to confirm" guard against an
/// accidental click on an irreversible bulk action — and OtpCode must be the 6-digit code SMS'd
/// to the agency manager's mobile (owner decision 2026-09-02: destructive operations need a
/// second factor that is not the logged-in user's session).</summary>
public sealed record ClearAgencyDataRequest(string ConfirmCode, string? OtpCode = null);

public sealed record RequestDangerZoneOtpResponse(bool Sent);

/// <summary>docs/CUSTOMER-PORTAL-SPEC.md §3 — the agency's own customer-portal gateway (the
/// customer's down payment lands HERE, in the agency's own account; the inquiry fee's gateway is
/// the platform-level one). AgentMerchantId is only returned masked. A dedicated partial update,
/// not a field on the general PUT: the «تنظیمات درگاه پرداخت» sub-page saves only these fields,
/// so it can never clobber concurrent edits to the operational parameters.</summary>
public sealed record AgencyPaymentGatewayDto(
    string Name, string Code, string PaymentProvider, bool CustomerPortalEnabled,
    bool HasAgentMerchantId, string? AgentMerchantIdMasked, int PortalInvitationTtlHours,
    int PaymentLinkTtlDays = 60);

public sealed record UpdateAgencyPaymentGatewayRequest(
    string PaymentProvider, bool CustomerPortalEnabled, string? AgentMerchantId, int PortalInvitationTtlHours,
    int PaymentLinkTtlDays = 60);

/// <summary>«تنظیمات پنل پیامکی» — the agency's own SMS-panel credential. Which panel it belongs to
/// is the installation-wide Sms:Provider (ApiIr or ParsGreen), reported here only so the page can
/// label the field correctly; switching panels is a configuration change, not an agency action.
/// SmsApiKey is only returned masked, and null/whitespace on PUT keeps the stored one (the same
/// write-only contract as every other credential panel).</summary>
public sealed record AgencySmsPanelDto(
    string Name, string Code, bool HasSmsApiKey, string? SmsApiKeyMasked, string Provider = "ApiIr");

public sealed record UpdateAgencySmsPanelRequest(string? SmsApiKey);

/// <summary>«تنظیمات بله» — this agency's own bot. BotTokenMasked is only a reveal like
/// SmsApiKeyMasked; WebhookUrl is null until Enabled has been successfully wired up at least once.
/// ModuleEnabled is the owner-controlled module gate (owner decision 2026-12-18, read-only here) —
/// the panel lets the agency fill in a token regardless, but UpdateBalePanel refuses Enabled=true
/// while this is false, so the UI should show the module as locked.</summary>
public sealed record AgencyBalePanelDto(bool HasBotToken, string? BotTokenMasked, bool Enabled, string? WebhookUrl, bool ModuleEnabled);

/// <summary>Null/whitespace BotToken keeps the stored one, same shape as UpdateAgencySmsPanelRequest.
/// Enabled=true (re)issues the webhook token on first use and calls بله's setWebhook immediately.</summary>
public sealed record UpdateAgencyBalePanelRequest(string? BotToken, bool Enabled);

public sealed record UpdateAgencySettingsRequest(
    string Name, string? City, string? InsurerName,
    int SettlementDeadlineDays, string LockScope, bool ShiftOnHoliday,
    int MaxInstallments, string ReminderDaysBefore, int MaxOpenTabs,
    decimal DefaultServiceFee, string ServiceFeeMode, int DefaultWriteOffDays, int RenewalAutoWatchLeadDays,
    /// <summary>Null keeps the stored text; empty string clears it back to the system default.</summary>
    string? InstallmentContractText = null,
    /// <summary>Null keeps the stored mobile; empty string clears it (danger-zone OTP then refuses
    /// to start until a new one is set).</summary>
    string? DangerZoneManagerMobile = null,
    /// <summary>The agency's monthly collection target in TOMAN — the Today dashboard spreads it
    /// over the Jalali month to draw the daily goal line. Null (or zero) means no goal is
    /// configured and the chart draws no goal bar at all, rather than a fabricated zero target.</summary>
    decimal? MonthlyCollectionGoal = null,
    /// <summary>Null keeps the stored value.</summary>
    int? InsurerRemittanceDays = null,
    /// <summary>Null keeps the stored value; 0 turns the marketer digest off.</summary>
    int? MarketerDigestIntervalDays = null,
    /// <summary>Null keeps the stored value.</summary>
    bool? LoginTwoFactorEnabled = null);

using Aqsat.Api.Contracts;
using Aqsat.Application.Auth;
using Aqsat.Application.Common;
using Aqsat.Application.Platform;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Sms;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Aqsat.Api.Controllers;

/// <summary>
/// "مشخصات نمایندگی" — the agency's own identity (name/city/insurer) plus every operational
/// parameter CLAUDE.md insists must be configurable rather than hard-coded: settlement deadline
/// days, lock scope, holiday shifting, installment/tab ceilings, reminder offsets, service fee
/// default, and the P&amp;L write-off / renewal-watch thresholds Tasks 15/16 introduced. No
/// OrgSettings row is ever created at agency-creation time in this codebase (every job/controller
/// reading it already falls back to hard-coded defaults via `?? default` for exactly that reason)
/// — GET mirrors those same defaults when the row doesn't exist yet, and PUT upserts it.
/// </summary>
[ApiController]
[Route("api/settings/agency")]
public sealed class AgencySettingsController(
    AppDbContext dbContext, ICurrentUserContext currentUser, IAgencyOtpService agencyOtpService,
    IOptions<SmsOptions> smsOptions,
    Aqsat.Application.Bale.IBaleClient baleClient, IConfiguration configuration) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Permissions.PolicyReadOrSettingsWrite)]
    public async Task<ActionResult<AgencySettingsDto>> Get(CancellationToken ct)
    {
        var organization = await dbContext.Organizations.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == currentUser.ActiveOrganizationId, ct);
        if (organization is null)
        {
            return NotFound();
        }

        var settings = await dbContext.OrgSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.OrganizationId == currentUser.ActiveOrganizationId, ct);
        var defaults = new OrgSettings();

        var hasAnyPolicy = await dbContext.Policies.AsNoTracking().AnyAsync(ct);

        return Ok(new AgencySettingsDto(
            organization.Code, organization.Name, organization.City, organization.InsurerName,
            settings?.SettlementDeadlineDays ?? defaults.SettlementDeadlineDays,
            (settings?.LockScope ?? defaults.LockScope).ToString(),
            (settings?.DueDateRule ?? defaults.DueDateRule).ToString(),
            settings?.ShiftOnHoliday ?? defaults.ShiftOnHoliday,
            settings?.MaxInstallments ?? defaults.MaxInstallments,
            settings?.ReminderDaysBefore ?? defaults.ReminderDaysBefore,
            settings?.MaxOpenTabs ?? defaults.MaxOpenTabs,
            settings?.DefaultServiceFee ?? defaults.DefaultServiceFee,
            (settings?.ServiceFeeMode ?? defaults.ServiceFeeMode).ToString(),
            settings?.DefaultWriteOffDays ?? defaults.DefaultWriteOffDays,
            settings?.RenewalAutoWatchLeadDays ?? defaults.RenewalAutoWatchLeadDays,
            organization.AgencyCode, organization.AgencyCode is not null && hasAnyPolicy,
            settings?.InstallmentContractText,
            settings?.DangerZoneManagerMobile,
            settings?.MonthlyCollectionGoal,
            settings?.InsurerRemittanceDays ?? defaults.InsurerRemittanceDays,
            settings?.MarketerDigestIntervalDays ?? defaults.MarketerDigestIntervalDays,
            settings?.LoginTwoFactorEnabled ?? defaults.LoginTwoFactorEnabled));
    }

    /// <summary>docs/TASK-24-POLICY-NUMBER.md §4.3 — "پس از اولین بیمه‌نامه قابل تغییر نیست...
    /// در سطح سرویس قفل شود، نه فقط UI": once any policy exists for this agency, the code is
    /// permanently locked here regardless of what the UI allows.</summary>
    [HttpPut("agency-code")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<AgencySettingsDto>> UpdateAgencyCode(UpdateAgencyCodeRequest request, CancellationToken ct)
    {
        var organization = await dbContext.Organizations.FirstOrDefaultAsync(o => o.Id == currentUser.ActiveOrganizationId, ct);
        if (organization is null)
        {
            return NotFound();
        }

        var hasAnyPolicy = await dbContext.Policies.AsNoTracking().AnyAsync(ct);
        if (organization.AgencyCode is not null && hasAnyPolicy)
        {
            return ValidationProblem("کد نمایندگی پس از ثبت اولین بیمه‌نامه قابل تغییر نیست.");
        }

        organization.AgencyCode = request.AgencyCode.Trim();
        await dbContext.SaveChangesAsync(ct);

        return await Get(ct);
    }

    [HttpPut]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<AgencySettingsDto>> Update(UpdateAgencySettingsRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return ValidationProblem("نام نمایندگی الزامی است.");
        }

        if (request.SettlementDeadlineDays <= 0 || request.MaxInstallments <= 0 || request.MaxOpenTabs <= 0)
        {
            return ValidationProblem("مهلت تسویه، سقف اقساط و سقف تب‌ها باید مثبت باشند.");
        }

        if (!Enum.TryParse<LockScope>(request.LockScope, ignoreCase: true, out var lockScope))
        {
            return ValidationProblem("محدودهٔ قفل نامعتبر است.");
        }

        if (!Enum.TryParse<ServiceFeeMode>(request.ServiceFeeMode, ignoreCase: true, out var serviceFeeMode))
        {
            return ValidationProblem("حالت کارمزد خدمات نامعتبر است.");
        }

        if (!IsValidReminderOffsets(request.ReminderDaysBefore))
        {
            return ValidationProblem("روزهای یادآوری باید فهرستی از اعداد جدا‌شده با ویرگول باشد، مثلاً «7,3,0».");
        }

        if (request.MonthlyCollectionGoal is < 0)
        {
            return ValidationProblem("هدف وصول ماهانه نمی‌تواند منفی باشد.");
        }

        var organization = await dbContext.Organizations.FirstOrDefaultAsync(o => o.Id == currentUser.ActiveOrganizationId, ct);
        if (organization is null)
        {
            return NotFound();
        }

        organization.Name = request.Name.Trim();
        organization.City = string.IsNullOrWhiteSpace(request.City) ? null : request.City.Trim();
        organization.InsurerName = string.IsNullOrWhiteSpace(request.InsurerName) ? null : request.InsurerName.Trim();

        var settings = await dbContext.OrgSettings.FirstOrDefaultAsync(s => s.OrganizationId == currentUser.ActiveOrganizationId, ct);
        if (settings is null)
        {
            settings = new OrgSettings { OrganizationId = currentUser.ActiveOrganizationId };
            dbContext.OrgSettings.Add(settings);
        }

        settings.SettlementDeadlineDays = request.SettlementDeadlineDays;
        settings.LockScope = lockScope;
        settings.ShiftOnHoliday = request.ShiftOnHoliday;
        settings.MaxInstallments = request.MaxInstallments;
        settings.ReminderDaysBefore = request.ReminderDaysBefore.Trim();
        settings.MaxOpenTabs = request.MaxOpenTabs;
        settings.DefaultServiceFee = request.DefaultServiceFee;
        settings.ServiceFeeMode = serviceFeeMode;
        settings.DefaultWriteOffDays = request.DefaultWriteOffDays;
        settings.RenewalAutoWatchLeadDays = request.RenewalAutoWatchLeadDays;
        if (request.InsurerRemittanceDays is { } remitDays)
        {
            if (remitDays is < 1 or > 365)
            {
                return ValidationProblem("مهلت واریز به بیمهگر باید بین ۱ تا ۳۶۵ روز باشد.");
            }
            settings.InsurerRemittanceDays = remitDays;
        }

        if (request.MarketerDigestIntervalDays is { } digestDays)
        {
            if (digestDays is < 0 or > 31)
            {
                return ValidationProblem("فاصلهٔ پیامک خلاصهٔ بازاریاب باید بین ۰ (خاموش) تا ۳۱ روز باشد.");
            }
            settings.MarketerDigestIntervalDays = digestDays;
        }

        if (request.LoginTwoFactorEnabled is { } loginTwoFactor)
        {
            settings.LoginTwoFactorEnabled = loginTwoFactor;
        }

        // Zero and null both mean "no goal". Normalised to null so the stored value is
        // unambiguous and the dashboard has one thing to test (TodayMath treats "not > 0" as
        // unset), rather than two spellings of the same absence.
        var goal = request.MonthlyCollectionGoal is > 0 ? request.MonthlyCollectionGoal : null;
        var goalChanged = settings.MonthlyCollectionGoal != goal;
        settings.MonthlyCollectionGoal = goal;
        // Null = keep the stored contract text; empty string = clear back to the system default.
        if (request.InstallmentContractText is not null)
        {
            var text = request.InstallmentContractText.Trim();
            settings.InstallmentContractText = text.Length == 0 ? null : text;
        }

        if (request.DangerZoneManagerMobile is not null)
        {
            var mobile = request.DangerZoneManagerMobile.Trim();
            if (mobile.Length > 0 && !IsValidMobile(mobile))
            {
                return ValidationProblem("شمارهٔ موبایل مدیر نمایندگی معتبر نیست (مثال: 09123456789).");
            }

            settings.DangerZoneManagerMobile = mobile.Length == 0 ? null : mobile;
        }

        // OrgSettings is not IAuditableEntity, so the automatic audit override (rule 29) does not
        // reach it. Changing the agency's target is a decision worth being able to trace later, so
        // it gets a manual row — composed here, at write time (rule 31).
        if (goalChanged)
        {
            dbContext.AuditEntries.Add(new AuditEntry
            {
                AgencyId = currentUser.ActiveOrganizationId,
                UserId = currentUser.UserId,
                UserDisplayName = currentUser.DisplayName,
                EntityType = nameof(OrgSettings),
                EntityId = currentUser.ActiveOrganizationId,
                PolicyId = Guid.Empty,
                Action = AuditAction.Updated,
                Description = goal is null
                    ? "هدف وصول ماهانه برداشته شد"
                    : $"هدف وصول ماهانه به {goal.Value:N0} تومان تغییر کرد",
                OccurredAt = DateTimeOffset.UtcNow,
                IpAddress = CurrentRequestContext.IpAddress,
            });
        }

        await dbContext.SaveChangesAsync(ct);

        return await Get(ct);
    }

    /// <summary>«تنظیمات درگاه پرداخت» — the gateway half of the agency settings as its own
    /// endpoint. The agency's gateway receives ONLY its own customers' down payments and
    /// installments; the inquiry fee goes through the owner's platform gateway (two independent
    /// accounts that must never interfere — owner decision 2026-09-01).</summary>
    [HttpGet("payment-gateway")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<AgencyPaymentGatewayDto>> GetPaymentGateway(CancellationToken ct)
    {
        var organization = await dbContext.Organizations.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == currentUser.ActiveOrganizationId, ct);
        if (organization is null)
        {
            return NotFound();
        }

        var settings = await dbContext.OrgSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.OrganizationId == currentUser.ActiveOrganizationId, ct);
        var defaults = new OrgSettings();

        return Ok(new AgencyPaymentGatewayDto(
            organization.Name, organization.Code,
            (settings?.PaymentProvider ?? defaults.PaymentProvider).ToString(),
            settings?.CustomerPortalEnabled ?? defaults.CustomerPortalEnabled,
            !string.IsNullOrWhiteSpace(settings?.AgentMerchantId),
            Mask(settings?.AgentMerchantId),
            settings?.PortalInvitationTtlHours ?? defaults.PortalInvitationTtlHours,
            settings?.PaymentLinkTtlDays ?? defaults.PaymentLinkTtlDays));
    }

    [HttpPut("payment-gateway")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<AgencyPaymentGatewayDto>> UpdatePaymentGateway(
        UpdateAgencyPaymentGatewayRequest request, CancellationToken ct)
    {
        if (!Enum.TryParse<PaymentProvider>(request.PaymentProvider, ignoreCase: true, out var paymentProvider))
        {
            return ValidationProblem("درگاه پرداخت نامعتبر است.");
        }

        if (request.PortalInvitationTtlHours <= 0)
        {
            return ValidationProblem("مدت اعتبار لینک باید مثبت باشد.");
        }

        if (request.PaymentLinkTtlDays <= 0)
        {
            return ValidationProblem("مدت اعتبار لینک پرداخت قسط باید مثبت باشد.");
        }

        var settings = await dbContext.OrgSettings.FirstOrDefaultAsync(s => s.OrganizationId == currentUser.ActiveOrganizationId, ct);
        if (settings is null)
        {
            settings = new OrgSettings { OrganizationId = currentUser.ActiveOrganizationId };
            dbContext.OrgSettings.Add(settings);
        }

        settings.PaymentProvider = paymentProvider;
        settings.CustomerPortalEnabled = request.CustomerPortalEnabled;
        // Null/whitespace = keep the stored credential — same contract as the platform panel and
        // ApiIrSettings: an ordinary save can never wipe a working merchant ID.
        if (!string.IsNullOrWhiteSpace(request.AgentMerchantId))
        {
            settings.AgentMerchantId = request.AgentMerchantId.Trim();
        }
        settings.PortalInvitationTtlHours = request.PortalInvitationTtlHours;
        settings.PaymentLinkTtlDays = request.PaymentLinkTtlDays;

        await dbContext.SaveChangesAsync(ct);

        return await GetPaymentGateway(ct);
    }

    /// <summary>«تنظیمات پنل پیامکی» — the agency's own api.ir key for sending SMS. Empty key =
    /// fall back to the platform-level key, so GET distinguishes "has its own" from "inheriting".</summary>
    [HttpGet("sms-panel")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<AgencySmsPanelDto>> GetSmsPanel(CancellationToken ct)
    {
        var organization = await dbContext.Organizations.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == currentUser.ActiveOrganizationId, ct);
        if (organization is null)
        {
            return NotFound();
        }

        var settings = await dbContext.OrgSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.OrganizationId == currentUser.ActiveOrganizationId, ct);

        return Ok(new AgencySmsPanelDto(
            organization.Name, organization.Code,
            !string.IsNullOrWhiteSpace(settings?.SmsApiKey),
            Mask(settings?.SmsApiKey),
            smsOptions.Value.Provider.ToString()));
    }

    [HttpPut("sms-panel")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<AgencySmsPanelDto>> UpdateSmsPanel(UpdateAgencySmsPanelRequest request, CancellationToken ct)
    {
        var settings = await dbContext.OrgSettings.FirstOrDefaultAsync(s => s.OrganizationId == currentUser.ActiveOrganizationId, ct);
        if (settings is null)
        {
            settings = new OrgSettings { OrganizationId = currentUser.ActiveOrganizationId };
            dbContext.OrgSettings.Add(settings);
        }

        // Null/whitespace = keep the stored credential — an ordinary save can never wipe a working key.
        if (!string.IsNullOrWhiteSpace(request.SmsApiKey))
        {
            settings.SmsApiKey = request.SmsApiKey.Trim();
        }

        await dbContext.SaveChangesAsync(ct);

        return await GetSmsPanel(ct);
    }

    /// <summary>«تنظیمات بله» — بات اختصاصی این نمایندگی. BotToken is write-only like SmsApiKey.
    /// Enabling (re)issues the webhook token on first use and calls بله's setWebhook immediately, so
    /// a saved-but-not-wired-up state never happens silently (rule 15).</summary>
    [HttpGet("bale-panel")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<AgencyBalePanelDto>> GetBalePanel(CancellationToken ct)
    {
        var settings = await dbContext.OrgSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.OrganizationId == currentUser.ActiveOrganizationId, ct);
        var apiPublicBaseUrl = await ResolveApiPublicBaseUrlAsync(ct);

        return Ok(new AgencyBalePanelDto(
            !string.IsNullOrWhiteSpace(settings?.BaleBotToken),
            Mask(settings?.BaleBotToken),
            settings?.BaleEnabled ?? false,
            BuildWebhookUrl(settings?.BaleWebhookToken, apiPublicBaseUrl),
            settings?.BaleModuleEnabled ?? false));
    }

    [HttpPut("bale-panel")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<AgencyBalePanelDto>> UpdateBalePanel(UpdateAgencyBalePanelRequest request, CancellationToken ct)
    {
        var agencyId = currentUser.ActiveOrganizationId;
        var settings = await dbContext.OrgSettings.FirstOrDefaultAsync(s => s.OrganizationId == agencyId, ct);
        if (settings is null)
        {
            settings = new OrgSettings { OrganizationId = agencyId };
            dbContext.OrgSettings.Add(settings);
        }

        // Owner-controlled module gate (owner decision 2026-12-18) — an agency can fill in and keep
        // a bot token regardless, but can never turn Enabled on until the owner has sold/enabled the
        // module for it.
        if (request.Enabled && !settings.BaleModuleEnabled)
        {
            return ValidationProblem("این ماژول برای نمایندگی شما فعال نشده است؛ لطفاً با پشتیبانی تماس بگیرید.");
        }

        // Null/whitespace = keep the stored token — an ordinary save can never wipe a working bot.
        if (!string.IsNullOrWhiteSpace(request.BotToken))
        {
            settings.BaleBotToken = request.BotToken.Trim();
        }
        settings.BaleEnabled = request.Enabled;

        if (request.Enabled)
        {
            if (string.IsNullOrWhiteSpace(settings.BaleBotToken))
            {
                return ValidationProblem("ابتدا توکن بات بله را وارد کنید.");
            }

            var apiPublicBaseUrl = await ResolveApiPublicBaseUrlAsync(ct);
            if (string.IsNullOrWhiteSpace(apiPublicBaseUrl))
            {
                return ValidationProblem("آدرس عمومی سرور برای بله پیکربندی نشده است؛ آن را در پنل مالک (تنظیمات بله) تنظیم کنید.");
            }

            if (!IsHttpsPublicBaseUrl(apiPublicBaseUrl))
            {
                return ValidationProblem("آدرس عمومی سرور برای وبهوک بله باید با https شروع شود؛ آن را در پنل مالک (تنظیمات بله) اصلاح کنید.");
            }

            if (string.IsNullOrWhiteSpace(settings.BaleWebhookToken))
            {
                settings.BaleWebhookToken = GenerateWebhookToken();
                dbContext.BaleWebhookTokenIndex.Add(new BaleWebhookTokenIndex
                {
                    AgencyId = agencyId,
                    Token = settings.BaleWebhookToken,
                });
            }

            await dbContext.SaveChangesAsync(ct);

            var webhookUrl = BuildWebhookUrl(settings.BaleWebhookToken, apiPublicBaseUrl)!;
            var wired = await baleClient.SetWebhookAsync(agencyId, webhookUrl, ct);
            if (wired == Aqsat.Application.Bale.BaleWebhookResult.NetworkFailure)
            {
                return ValidationProblem("اتصال به سرور بله برقرار نشد؛ دسترسی شبکهٔ سرور به بله را بررسی کنید.");
            }
            if (wired != Aqsat.Application.Bale.BaleWebhookResult.Ok)
            {
                return ValidationProblem("تنظیم وبهوک بله ناموفق بود؛ توکن بات را بررسی کنید.");
            }
        }
        else
        {
            await dbContext.SaveChangesAsync(ct);
        }

        return await GetBalePanel(ct);
    }

    private static string? BuildWebhookUrl(string? webhookToken, string? apiPublicBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(webhookToken))
        {
            return null;
        }
        var baseUrl = apiPublicBaseUrl?.TrimEnd('/');
        return string.IsNullOrWhiteSpace(baseUrl) ? null : $"{baseUrl}/api/bale/webhook/{webhookToken}";
    }

    /// <summary>Owner panel (PlatformBaleSettingsController) first, appsettings.*.json
    /// ("Bale:ApiPublicBaseUrl") as the fallback for an install that has not set the panel value
    /// yet — same precedence as GatewayPaymentCoordinator.ResolveCallbackBaseAsync.</summary>
    private async Task<string?> ResolveApiPublicBaseUrlAsync(CancellationToken ct)
    {
        var platformSettings = await dbContext.PlatformBaleSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        var fromPanel = platformSettings?.ApiPublicBaseUrl;
        return string.IsNullOrWhiteSpace(fromPanel) ? configuration["Bale:ApiPublicBaseUrl"] : fromPanel;
    }

    private static bool IsHttpsPublicBaseUrl(string value) =>
        Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && !string.IsNullOrWhiteSpace(uri.Host);

    private static string GenerateWebhookToken()
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Sends the 6-digit danger-zone confirmation code to the agency manager's mobile
    /// configured in settings — never to the logged-in user's own number (owner decision
    /// 2026-09-02: the code must reach a person accountable for the agency, not whoever happens
    /// to hold a session).</summary>
    [HttpPost("data/request-otp")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult<RequestDangerZoneOtpResponse>> RequestDangerZoneOtp(CancellationToken ct)
    {
        var settings = await dbContext.OrgSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.OrganizationId == currentUser.ActiveOrganizationId, ct);
        var mobile = settings?.DangerZoneManagerMobile?.Trim();

        if (string.IsNullOrWhiteSpace(mobile))
        {
            return ValidationProblem("ابتدا شمارهٔ موبایل مدیر نمایندگی را در تنظیمات وارد کنید.");
        }

        var sent = await agencyOtpService.SendAsync(currentUser.ActiveOrganizationId, mobile, ct);
        if (!sent)
        {
            return ValidationProblem("ارسال پیامک ناموفق بود. پنل پیامکی را بررسی کنید و دوباره تلاش کنید.");
        }

        return Ok(new RequestDangerZoneOtpResponse(true));
    }

    /// <summary>Wipes this agency's core operational records — policies, installments,
    /// payments/allocations, collateral, commission entries, and collection contacts — via
    /// soft-delete (CLAUDE.md rule 7: no hard deletes, so this is reversible at the database level
    /// even though there is no undo UI). Customers and users are left untouched. Deliberately
    /// NOT wiped (product decision — see the class owner): payment cheques, commission payouts,
    /// gateway transactions, expenses, insurer remittances, renewal watches, risk assessments/
    /// reviews, and import batches. The seven bulk updates and the audit row run in ONE transaction:
    /// a partial wipe that persisted without its audit row would be unattributable. Meant for
    /// clearing test data before real use, not a routine action — gated behind typing the agency's
    /// own Code back AND a 6-digit SMS code sent to the agency manager's mobile.</summary>
    [HttpDelete("data")]
    [Authorize(Policy = Permissions.SettingsWrite)]
    public async Task<ActionResult> ClearData(ClearAgencyDataRequest request, CancellationToken ct)
    {
        var organization = await dbContext.Organizations.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == currentUser.ActiveOrganizationId, ct);
        if (organization is null)
        {
            return NotFound();
        }

        if (!string.Equals(request.ConfirmCode?.Trim(), organization.Code, StringComparison.Ordinal))
        {
            return ValidationProblem("کد تأیید با کد نمایندگی مطابقت ندارد.");
        }

        var agencyId = currentUser.ActiveOrganizationId;

        if (string.IsNullOrWhiteSpace(request.OtpCode) || !agencyOtpService.Verify(agencyId, request.OtpCode.Trim()))
        {
            return ValidationProblem("کد تأیید پیامکی نامعتبر یا منقضی است.");
        }

        var now = DateTimeOffset.UtcNow;

        // ONE transaction for the wholesale soft-delete AND the audit row (CLAUDE.md rules 7/29):
        // a failure after the third bulk update must roll every earlier one back, and the wipe must
        // never be committable without the audit entry that attributes it. ExecuteUpdateAsync joins
        // the ambient transaction, and await-disposing without Commit rolls back on any throw.
        await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

        await dbContext.PaymentAllocations.Where(a => a.AgencyId == agencyId && !a.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDeleted, true).SetProperty(a => a.DeletedAt, now), ct);
        await dbContext.Payments.Where(p => p.AgencyId == agencyId && !p.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDeleted, true).SetProperty(p => p.DeletedAt, now), ct);
        await dbContext.CommissionEntries.Where(c => c.AgencyId == agencyId && !c.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true).SetProperty(c => c.DeletedAt, now), ct);
        await dbContext.Collaterals.Where(c => c.AgencyId == agencyId && !c.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true).SetProperty(c => c.DeletedAt, now), ct);
        await dbContext.CollectionContacts.Where(c => c.AgencyId == agencyId && !c.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsDeleted, true).SetProperty(c => c.DeletedAt, now), ct);
        await dbContext.Installments.Where(i => i.AgencyId == agencyId && !i.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsDeleted, true).SetProperty(i => i.DeletedAt, now), ct);
        await dbContext.Policies.Where(p => p.AgencyId == agencyId && !p.IsDeleted)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDeleted, true).SetProperty(p => p.DeletedAt, now), ct);

        // ExecuteUpdateAsync above is a bulk SQL statement, bypassing AppDbContext's per-entity
        // SaveChangesAsync audit override (rule 29) entirely — a manual row here is the only way an
        // action this destructive still ends up in the audit trail. Guid.Empty stands in for
        // PolicyId since this touches every policy in the agency, not one.
        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = agencyId,
            UserId = currentUser.UserId,
            UserDisplayName = currentUser.DisplayName,
            EntityType = nameof(Organization),
            EntityId = agencyId,
            PolicyId = Guid.Empty,
            Action = AuditAction.Updated,
            Description = $"پاکسازی کامل دادهٔ نمایندگی «{organization.Name}» (بیمه‌نامه‌ها، اقساط، پرداخت‌ها، وثیقه‌ها، تماس‌های وصول)",
            OccurredAt = now,
            IpAddress = CurrentRequestContext.IpAddress,
        });
        await dbContext.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return NoContent();
    }

    private static bool IsValidReminderOffsets(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .All(part => int.TryParse(part, out var n) && n >= 0);

    /// <summary>Same masking rule as ApiIrSettingsController/PlatformPaymentController — the
    /// merchant ID is write-only through this API; GET never returns it in clear.</summary>
    private static string? Mask(string? merchantId) =>
        string.IsNullOrWhiteSpace(merchantId) ? null
        : merchantId.Length <= 8 ? "••••"
        : $"{merchantId[..4]}••••{merchantId[^4..]}";

    private ActionResult ValidationProblem(string message) => BadRequest(new ProblemDetails
    {
        Status = StatusCodes.Status400BadRequest,
        Title = message,
    });

    private static bool IsValidMobile(string mobile) =>
        System.Text.RegularExpressions.Regex.IsMatch(mobile, @"^09\d{9}$");
}

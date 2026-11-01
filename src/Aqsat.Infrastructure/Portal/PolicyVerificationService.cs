using Aqsat.Application.ApiIr;
using Aqsat.Application.Common;
using Aqsat.Application.Payments;
using Aqsat.Application.Sms;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Aqsat.Infrastructure.Portal;

public sealed record PolicyVerificationResult(CustomerPortalInvitation Invitation, bool SmsSent);

public sealed record InquiryRunResult(bool Succeeded, string? Error);

/// <summary>Everything the public portal page renders for one token — stage extras are null for a
/// plain inquiry-fee link (PolicyId null) and for stages where the customer must not see them
/// yet (contract/installments only after the agency approves).</summary>
public sealed record PublicPortalStageInfo(
    CustomerPortalInvitation Invitation,
    Guid AgencyId,
    string CustomerDisplayName,
    string PolicyNumber,
    string ContractText,
    IReadOnlyList<(int SeqNo, DateOnly DueDate, decimal Amount)> Installments);

/// <summary>
/// The staged issuance-verification chain between wizard steps 3 and 4 (owner decision
/// 2026-09-01, funding reworked by owner decision 2026-10-13 change 1): the start mints a
/// zero-fee, already-settled portal link and fires the credit inquiries immediately (api.ir
/// UnpaidCheque + ActiveLoans — one agency verification credit each) → agency decision → customer
/// contract approval → down payment. The customer never pays an inquiry fee through the platform;
/// they pay the agency directly, off-platform. Operator actions run in the caller's
/// RLS scope; token actions resolve the agency through the RLS-exempt token index exactly like
/// PortalInvitationService. Rejection cancels the policy — «براش بیمه اقساطی تعریف نشود».
/// </summary>
public sealed class PolicyVerificationService(
    AppDbContext dbContext,
    IApiIrClient apiIrClient,
    ISmsSender smsSender,
    GatewayPaymentCoordinator coordinator,
    AgencyCreditService creditService,
    IConfiguration configuration,
    ILogger<PolicyVerificationService> logger)
{
    /// <summary>Credit-inquiry cache window (CLAUDE.md rule 26) — a report younger than this is
    /// reused by the wizard instead of re-queried, so the inquiry (and its credit) is spent at most
    /// once per customer per 30 days.</summary>
    public static readonly TimeSpan ReportReuseWindow = TimeSpan.FromDays(30);

    public async Task<PolicyVerificationResult> CreateForPolicyAsync(
        Guid policyId, Guid currentUserId, CancellationToken ct = default)
    {
        var agencyId = AgencyContext.Current
            ?? throw new PortalInvitationException("دامنهٔ نمایندگی نامعتبر است.");

        var policy = await dbContext.Policies.FirstOrDefaultAsync(p => p.Id == policyId, ct)
            ?? throw new PortalInvitationException("بیمه‌نامه یافت نشد.");

        if (!policy.IsInstallment)
        {
            throw new PortalInvitationException("این بیمه‌نامه نقدی است و نیازی به اعتبارسنجی اقساطی ندارد.");
        }

        // Defense in depth: installment policies created while the owner's VerificationEnabled
        // switch is off stamp RequiresVerification=false, but an operator could still open the
        // step-4 URL directly (or call this endpoint while the switch is off). The switch is the
        // live authority; the flag only documents the creation state.
        var verificationEnabled = await dbContext.PlatformPaymentSettings
            .AsNoTracking()
            .Select(s => (bool?)s.VerificationEnabled)
            .FirstOrDefaultAsync(ct) ?? true;
        if (!verificationEnabled)
        {
            throw new PortalInvitationException("اعتبارسنجی اقساطی در حال حاضر توسط مالک پلتفرم غیرفعال است؛ صدور بدون اعتبارسنجی انجام می‌شود.");
        }

        if (policy.InstallmentCount == 0)
        {
            throw new PortalInvitationException("ابتدا زمان‌بندی اقساط (مرحلهٔ ۳) را تکمیل کنید.");
        }

        if (policy.Status is not (PolicyStatus.Active or PolicyStatus.PendingConfirmation))
        {
            throw new PortalInvitationException("بیمه‌نامه لغوشده یا نهایی‌نشده است و فرایند اعتبارسنجی را نمی‌پذیرد.");
        }

        var customer = await dbContext.Customers.AsNoTracking()
            .FirstAsync(c => c.Id == policy.CustomerId, ct);
        if (string.IsNullOrWhiteSpace(customer.Mobile))
        {
            throw new PortalInvitationException("شمارهٔ همراه مشتری ثبت نشده است؛ برای ارسال لینک ابتدا آن را کامل کنید.");
        }

        // Passport-only customers (owner decision 2026-09-21) get the FULL verification chain —
        // the chain just runs without the external inquiry step (RunInquiriesAsync skips it and
        // advances straight to ReportReady with a null report). Blocking the chain here would
        // make a passport-only customer unissuable, which the owner decision forbids.
        if (string.IsNullOrWhiteSpace(customer.NationalId) && customer.Kind != CustomerKind.ForeignPassportOnly)
        {
            throw new PortalInvitationException("کد ملی مشتری ثبت نشده است؛ استعلام اعتباری بدون کد ملی ممکن نیست.");
        }

        var openChain = await dbContext.CustomerPortalInvitations.AsNoTracking()
            .AnyAsync(i => i.PolicyId == policyId
                && i.Stage != PolicyVerificationStage.Completed
                && i.Stage != PolicyVerificationStage.Rejected
                && !i.IsDeleted, ct);
        if (openChain)
        {
            throw new PortalInvitationException("برای این بیمه‌نامه یک فرایند اعتبارسنجی باز وجود دارد.");
        }

        var activeInvitation = await dbContext.CustomerPortalInvitations.AsNoTracking()
            .FirstOrDefaultAsync(
                i => i.CustomerId == customer.Id && i.Status == PortalInvitationStatus.Pending && !i.IsDeleted, ct);
        if (activeInvitation is not null)
        {
            throw new PortalInvitationException(
                $"برای این مشتری یک لینک فعال تا {activeInvitation.ExpiresAtUtc:yyyy-MM-dd HH:mm} UTC موجود است. ابتدا آن را تکمیل یا منتظر انقضا بمانید.");
        }

        var settings = await dbContext.OrgSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.OrganizationId == agencyId, ct);
        var defaults = new OrgSettings();
        if (settings?.CustomerPortalEnabled is not true)
        {
            throw new PortalInvitationException(
                "پورتال مشتری برای این نمایندگی فعال نیست. ابتدا آن را در تنظیمات نمایندگی فعال کنید.");
        }

        var ttlHours = settings.PortalInvitationTtlHours != 0 ? settings.PortalInvitationTtlHours : defaults.PortalInvitationTtlHours;

        // The inquiry fee is NEVER collected through the platform from here on (owner decision
        // 2026-10-13, change 1): each api.ir inquiry is funded by one credit from the agency's
        // pre-bought block, and the customer pays the agency directly, off-platform. The link
        // minted below is therefore settled at zero from the start — its remaining jobs are
        // status, contract approval and the down payment. (Legacy FeePending rows created before
        // this decision stay payable through the old path until they expire.)

        // A fresh report — standalone (customer-file portal link) or from a previous policy chain —
        // inside the 30-day cache window (CLAUDE.md rule 26) is reused instead of spending a
        // credit and re-querying api.ir: the chain starts at ReportReady with no new inquiry and
        // no SMS (owner decision 2026-09-03). The report row itself is COPIED onto this policy with
        // its original RetrievedAtUtc preserved.
        var reuseCutoff = DateTimeOffset.UtcNow - ReportReuseWindow;
        var reusableReport = await dbContext.CreditReports.AsNoTracking()
            .Where(r => r.CustomerId == customer.Id
                && r.RawSuccess
                && r.RetrievedAtUtc >= reuseCutoff)
            .OrderByDescending(r => r.RetrievedAtUtc)
            .ThenByDescending(r => r.BizId)
            .FirstOrDefaultAsync(ct);

        var now = DateTimeOffset.UtcNow;

        // Credit gate BEFORE anything exists (owner decision 2026-10-13, change 1): a zero balance
        // refuses the start with the one clear Persian message and mints NO link and NO SMS — not
        // after a link already went out. Mirrors RunInquiriesAsync's shortcut: a passport-only
        // chain runs without api.ir at all, so it must not demand credits either.
        var externalInquiryApplies = customer.NationalId is not null
            && customer.Kind != CustomerKind.ForeignPassportOnly;
        if (reusableReport is null && externalInquiryApplies
            && !await creditService.HasCreditsAsync(agencyId, ct))
        {
            throw new PortalInvitationException(AgencyCreditService.InsufficientCreditsMessage);
        }
        var invitation = new CustomerPortalInvitation
        {
            // Client-side key: the reuse path's audit row (written in this same SaveChanges)
            // references the invitation by Id, which a NEWSEQUENTIALID() key only gets after the
            // insert (CLAUDE.md rule 1 allows either generator).
            Id = SequentialGuidGenerator.Next(),
            AgencyId = agencyId,
            CustomerId = customer.Id,
            PolicyId = policy.Id,
            Token = GenerateToken(),
            InquiryFeeToman = 0,
            DownPaymentAmountToman = policy.DownPayment,
            CreatedByUserId = currentUserId,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(ttlHours),
            // Paid at zero from creation — new chains have no fee stage at all (the inquiry below
            // is credit-funded), and Status=Paid keeps the link immune to the lazy Pending→Expired
            // flip while it waits for contract approval and the down payment.
            Status = PortalInvitationStatus.Paid,
            PaidAtUtc = now,
            PaidAmountToman = 0,
            Stage = reusableReport is null ? PolicyVerificationStage.FeePaid : PolicyVerificationStage.ReportReady,
        };
        dbContext.CustomerPortalInvitations.Add(invitation);
        dbContext.PortalInvitationTokenIndex.Add(new PortalInvitationTokenIndex
        {
            AgencyId = agencyId,
            Token = invitation.Token,
            InvitationId = invitation.Id,
        });

        if (reusableReport is not null)
        {
            dbContext.CreditReports.Add(new CreditReport
            {
                AgencyId = agencyId,
                PolicyId = policy.Id,
                CustomerId = reusableReport.CustomerId,
                ChequeCount = reusableReport.ChequeCount,
                ChequeSumAmountToman = reusableReport.ChequeSumAmountToman,
                ChequeSumBouncedAmountToman = reusableReport.ChequeSumBouncedAmountToman,
                ActiveLoansCount = reusableReport.ActiveLoansCount,
                LoanTotalAmountToman = reusableReport.LoanTotalAmountToman,
                LoanDebtTotalAmountToman = reusableReport.LoanDebtTotalAmountToman,
                LoanPastExpiredTotalAmountToman = reusableReport.LoanPastExpiredTotalAmountToman,
                LoanDeferredTotalAmountToman = reusableReport.LoanDeferredTotalAmountToman,
                LoanSuspiciousTotalAmountToman = reusableReport.LoanSuspiciousTotalAmountToman,
                LoanDishonoredAmountToman = reusableReport.LoanDishonoredAmountToman,
                RawSuccess = reusableReport.RawSuccess,
                RetrievedAtUtc = reusableReport.RetrievedAtUtc,
            });
            dbContext.AuditEntries.Add(new AuditEntry
            {
                AgencyId = agencyId,
                UserId = currentUserId,
                UserDisplayName = "نمایندگی",
                EntityType = nameof(CustomerPortalInvitation),
                EntityId = invitation.Id,
                PolicyId = policy.Id,
                Action = AuditAction.PolicyVerification,
                Description =
                    $"بازیافت استعلام اعتباری قبلی ({reusableReport.RetrievedAtUtc:yyyy-MM-dd HH:mm} UTC) برای بیمه‌نامهٔ {policy.PolicyNumber} — بدون کارمزد و استعلام مجدد",
                OccurredAt = now,
            });
            await dbContext.SaveChangesAsync(ct);
            return new PolicyVerificationResult(invitation, false);
        }
        await dbContext.SaveChangesAsync(ct);

        // The status-link SMS first (no payment language — nothing is owed): the customer learns
        // where to watch the chain; the agency-decision SMS later re-sends the same link for the
        // contract approval and the down payment.
        var smsSent = false;
        try
        {
            smsSent = await smsSender.SendAsync(customer.Mobile!, BuildLinkSms(customer.FullName, invitation.Token, ttlHours), agencyId, ct);
        }
        catch (Exception ex)
        {
            // Never an empty catch (rule 15) — the link exists and the operator can hand it over
            // manually, so this is surfaced as a warning, not swallowed.
            logger.LogWarning(ex, "Policy-verification SMS failed for policy {PolicyId}.", policyId);
        }

        // Direct inquiry — the «مستقیم برود برای استعلام» half of owner decision 2026-10-13,
        // change 1. The pre-flight above plus the atomic spend inside RunInquiriesAsync keep it
        // race-free: on success the chain lands at ReportReady with exactly one credit consumed;
        // on any refusal it stays at FeePaid — retryable through POST retry-inquiries, never
        // half-spent and never billed to the customer.
        await RunInquiriesAsync(invitation, agencyId, ct);

        return new PolicyVerificationResult(invitation, smsSent);
    }

    /// <summary>The wizard's step-3.5 view: the policy's open chain and its credit report, if any.
    /// A null Invitation means no chain was ever started. The third element carries the Persian
    /// «اعمال نشد» reason when the external inquiry was deliberately skipped for this chain's
    /// customer (passport-only kind, owner decision 2026-09-21) — the UI shows it explicitly
    /// instead of an empty report (rules 15/17).</summary>
    public async Task<(CustomerPortalInvitation? Invitation, CreditReport? Report, string? ExternalInquiryNotApplicableReason)> GetStatusAsync(
        Guid policyId, CancellationToken ct = default)
    {
        var invitation = await dbContext.CustomerPortalInvitations.AsNoTracking()
            .Where(i => i.PolicyId == policyId && !i.IsDeleted)
            .OrderByDescending(i => i.BizId)
            .FirstOrDefaultAsync(ct);

        var report = invitation is null
            ? null
            : await dbContext.CreditReports.AsNoTracking()
                .Where(r => r.PolicyId == policyId)
                .OrderByDescending(r => r.BizId)
                .FirstOrDefaultAsync(ct);

        string? notApplicableReason = null;
        if (invitation is not null && report is null)
        {
            var customer = await dbContext.Customers.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == invitation.CustomerId, ct);
            if (customer is { Kind: CustomerKind.ForeignPassportOnly })
            {
                notApplicableReason =
                    "اتباع بدون کد ملی — استعلام اعتباری خارجی اعمال نمی‌شود؛ تصمیم بر اساس سوابق داخلی نمایندگی گرفته شود.";
            }
            else if (customer is { NationalId: null })
            {
                notApplicableReason = "مشتری فاقد کد ملی ثبت‌شده است — استعلام اعتباری خارجی اعمال نمی‌شود.";
            }
        }

        return (invitation, report, notApplicableReason);
    }

    /// <summary>Runs both credit inquiries for an invitation whose fee stage is settled — a
    /// zero-fee, credit-funded chain (owner decision 2026-10-13, change 1), a legacy link the
    /// customer actually paid for, for a policy chain (invitation.PolicyId set) or a standalone
    /// customer-file link (PolicyId null, owner decision 2026-09-03). Callers must already hold
    /// the invitation's agency scope (the chain start's ambient operator scope,
    /// PortalInvitationService's open connection, or the retry endpoint's ambient scope). A
    /// refused run (zero credits, api.ir rejection) leaves the stage at FeePaid and returns the
    /// Persian error — the chain is retryable (POST /verification/retry-inquiries) and the
    /// customer was never charged;
    /// a sandboxed call yields a report with RawSuccess=false so the representative sees "no
    /// real data" instead of silent zeros.</summary>
    public async Task<InquiryRunResult> RunInquiriesAsync(
        CustomerPortalInvitation invitation, Guid agencyId, CancellationToken ct = default)
    {
        var policy = invitation.PolicyId is null
            ? null
            : await dbContext.Policies.AsNoTracking()
                .FirstAsync(p => p.Id == invitation.PolicyId, ct);
        var customer = await dbContext.Customers.AsNoTracking()
            .FirstAsync(c => c.Id == invitation.CustomerId, ct);

        // Foreign nationals with no national ID (owner decision 2026-09-21) are issued fully —
        // but the external inquiry step CANNOT run: there is nothing api.ir can look up. This is
        // an explicit not-applicable state, not an error and not an empty result (rules 15/17):
        // the chain advances straight to ReportReady with a null report so the agency's decision
        // step relies on internal history alone. The audit row records exactly why.
        if (customer.Kind == CustomerKind.ForeignPassportOnly || customer.NationalId is null)
        {
            invitation.Stage = PolicyVerificationStage.ReportReady;

            var reason = customer.Kind == CustomerKind.ForeignPassportOnly
                ? "اتباع بدون کد ملی — استعلام اعتباری خارجی اعمال نمی‌شود؛ ارزیابی فقط بر اساس سوابق داخلی نمایندگی انجام می‌شود."
                : "مشتری فاقد کد ملی ثبت‌شده است — استعلام اعتباری خارجی اعمال نمی‌شود.";

            dbContext.AuditEntries.Add(new AuditEntry
            {
                AgencyId = agencyId,
                UserId = Guid.Empty,
                UserDisplayName = "سیستم",
                EntityType = nameof(CreditReport),
                EntityId = invitation.Id,
                PolicyId = invitation.PolicyId ?? Guid.Empty,
                Action = AuditAction.PolicyVerification,
                Description = $"استعلام اعتباری برای {customer.FullName} انجام نشد — {reason}",
                OccurredAt = DateTimeOffset.UtcNow,
            });
            await dbContext.SaveChangesAsync(ct);

            logger.LogInformation(
                "Credit inquiries skipped for customer {CustomerId} (kind={Kind}): no national ID to query.",
                invitation.CustomerId, customer.Kind);
            return new InquiryRunResult(true, null);
        }

        // Credit gate (owner decision 2026-10-13, change 1): a real api.ir inquiry costs the agency one
        // verification credit. Refuse up front when the balance is already zero, so the operator gets a
        // clear "buy more credits" message instead of a wasted api.ir call. The authoritative, race-free
        // spend is the atomic UPDATE in ConsumeForInquiryAsync below; this is the cheap pre-flight.
        if (!await creditService.HasCreditsAsync(agencyId, ct))
        {
            return new InquiryRunResult(false, AgencyCreditService.InsufficientCreditsMessage);
        }

        var cheque = await apiIrClient.UnpaidChequeAsync(customer.NationalId!, agencyId, ct);
        var loans = await apiIrClient.ActiveLoansAsync(customer.NationalId!, agencyId, ct);

        if (cheque is null || loans is null)
        {
            logger.LogWarning(
                "Credit inquiries for policy {PolicyId} were rejected by api.ir (cheque={ChequeOk}, loans={LoansOk}).",
                invitation.PolicyId, cheque is not null, loans is not null);
            return new InquiryRunResult(
                false, "استعلام اعتباری از سرویس استعلام رد شد. کلید یا اعتبار api.ir را بررسی کنید و دوباره تلاش کنید.");
        }

        // Authoritative, race-free spend (owner decision 2026-10-13, change 1): the api.ir call above
        // succeeded, so exactly one credit is due. Wrapped in the CreditReport's own transaction so
        // the balance decrement, its ledger row and the report commit or roll back together — a
        // failed save can never leave a spent-but-unrecorded credit behind. The atomic UPDATE inside
        // refuses the spend (returns null) when a concurrent inquiry already drained the last credit;
        // the chain then stays at FeePaid — retryable — with no half-spent state and no api.ir charge.
        await using var creditTx = await dbContext.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);
        var creditBalance = await creditService.ConsumeForInquiryAsync(
            agencyId, invitation.PolicyId, invitation.CustomerId,
            policy is not null
                ? $"اعتبارسنجی بیمه‌نامهٔ {policy.PolicyNumber}"
                : $"اعتبارسنجی مستقل مشتری {customer.FullName}",
            ct);
        if (creditBalance is null)
        {
            logger.LogWarning(
                "Credit spend refused for agency {AgencyId} after a successful api.ir inquiry (concurrent drain); chain stays FeePaid.",
                agencyId);
            return new InquiryRunResult(false,
                "اعتبار اعتبارسنجی این نمایندگی همین لحظه توسط درخواستی هم‌زمان به پایان رسید. پس از تهیهٔ اعتبار دوباره تلاش کنید.");
        }

        var report = new CreditReport
        {
            // Client-side key — the inquiry audit row references it by Id in this same
            // SaveChanges (rule 29); a database-generated key would leave the audit pointing at
            // EF's empty placeholder.
            Id = SequentialGuidGenerator.Next(),
            AgencyId = agencyId,
            PolicyId = invitation.PolicyId,
            CustomerId = invitation.CustomerId,
            ChequeCount = cheque.Count,
            ChequeSumAmountToman = RialToToman(cheque.SumAmountRial),
            ChequeSumBouncedAmountToman = RialToToman(cheque.SumBouncedAmountRial),
            ActiveLoansCount = loans.Count,
            LoanTotalAmountToman = RialToToman(loans.TotalAmountRial),
            LoanDebtTotalAmountToman = RialToToman(loans.DebtTotalAmountRial),
            LoanPastExpiredTotalAmountToman = RialToToman(loans.PastExpiredTotalAmountRial),
            LoanDeferredTotalAmountToman = RialToToman(loans.DeferredTotalAmountRial),
            LoanSuspiciousTotalAmountToman = RialToToman(loans.SuspiciousTotalAmountRial),
            LoanDishonoredAmountToman = RialToToman(loans.DishonoredRial),
            RawSuccess = cheque.Count is not null && loans.Count is not null,
            RetrievedAtUtc = DateTimeOffset.UtcNow,
        };
        dbContext.CreditReports.Add(report);

        invitation.Stage = PolicyVerificationStage.ReportReady;

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = agencyId,
            UserId = Guid.Empty,
            UserDisplayName = "سیستم",
            EntityType = nameof(CreditReport),
            EntityId = report.Id,
            PolicyId = invitation.PolicyId ?? Guid.Empty,
            Action = AuditAction.PolicyVerification,
            Description = policy is not null
                ? $"استعلام اعتباری بیمه‌نامهٔ {policy.PolicyNumber} انجام شد"
                : $"استعلام اعتباری مستقل مشتری {customer.FullName} انجام شد (لینک پورتال پروندهٔ مشتری)",
            OccurredAt = DateTimeOffset.UtcNow,
        });
        await dbContext.SaveChangesAsync(ct);

        // The credit spend (balance decrement + ledger row) and the report + its audit row are now
        // one committed unit — a crash anywhere before this line rolls all of them back together.
        await creditTx.CommitAsync(ct);

        if (customer.Mobile is { Length: > 0 })
        {
            try
            {
                await smsSender.SendAsync(
                    customer.Mobile,
                    $"{customer.FullName} عزیز، استعلام اعتباری شما انجام شد و پروندهٔ شما در حال بررسی نمایندگی است.",
                    agencyId, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Post-inquiry SMS failed for policy {PolicyId}.", invitation.PolicyId);
            }
        }

        return new InquiryRunResult(true, null);
    }

    /// <summary>The retry path for a failed inquiry run (stage still FeePaid — zero-fee
    /// credit-funded chains and legacy paid links alike).</summary>
    public async Task<InquiryRunResult> RetryInquiriesAsync(Guid policyId, CancellationToken ct = default)
    {
        var invitation = await GetOpenInvitationAsync(policyId, ct);
        if (invitation.Stage != PolicyVerificationStage.FeePaid)
        {
            return new InquiryRunResult(false, "برای تلاش مجدد، وضعیت باید «استعلام انجام‌نشده و قابل تلاش مجدد» باشد.");
        }

        var agencyId = invitation.AgencyId;
        var result = await RunInquiriesAsync(invitation, agencyId, ct);
        return result;
    }

    /// <summary>The retry path for a standalone (customer-file) link whose inquiry run failed —
    /// same contract as RetryInquiriesAsync but keyed by invitation id, because a standalone link
    /// has no policy to address it by.</summary>
    public async Task<InquiryRunResult> RetryStandaloneInquiriesAsync(Guid invitationId, CancellationToken ct = default)
    {
        var invitation = await dbContext.CustomerPortalInvitations
            .FirstOrDefaultAsync(i => i.Id == invitationId && i.PolicyId == null, ct);
        if (invitation is null)
        {
            throw new PortalInvitationException("لینک یافت نشد یا به بیمه‌نامه متصل است.");
        }

        if (invitation.Stage != PolicyVerificationStage.FeePaid)
        {
            return new InquiryRunResult(false, "برای تلاش مجدد، وضعیت باید «استعلام انجام‌نشده و قابل تلاش مجدد» باشد.");
        }

        return await RunInquiriesAsync(invitation, invitation.AgencyId, ct);
    }

    /// <summary>The customer's latest credit report — any PolicyId, standalone included — plus its
    /// reuse eligibility for the issuance wizard. Returns null when no report exists; the caller
    /// renders the empty state, never an error (rule 17 applies to scope, not to a genuinely
    /// report-less customer).</summary>
    public async Task<CreditReport?> GetLatestCustomerReportAsync(Guid customerId, CancellationToken ct = default)
    {
        return await dbContext.CreditReports.AsNoTracking()
            .Where(r => r.CustomerId == customerId)
            .OrderByDescending(r => r.RetrievedAtUtc)
            .ThenByDescending(r => r.BizId)
            .FirstOrDefaultAsync(ct);
    }

    public static bool IsReusable(CreditReport report) =>
        report.RawSuccess && report.RetrievedAtUtc >= DateTimeOffset.UtcNow - ReportReuseWindow;

    /// <summary>Approve keeps the chain moving; reject is terminal and cancels the policy with it.</summary>
    public async Task<PolicyVerificationResult> AgencyDecisionAsync(
        Guid policyId, bool approve, Guid currentUserId, string userDisplayName, CancellationToken ct = default)
    {
        var invitation = await GetOpenInvitationAsync(policyId, ct);
        var policy = await dbContext.Policies.FirstAsync(p => p.Id == policyId, ct);

        if (invitation.Stage != PolicyVerificationStage.ReportReady)
        {
            throw new PortalInvitationException("برای تصمیم‌گیری، ابتدا گزارش اعتباری باید آماده شود.");
        }

        var report = await dbContext.CreditReports.AsNoTracking()
            .Where(r => r.PolicyId == policyId)
            .OrderByDescending(r => r.RetrievedAtUtc)
            .ThenByDescending(r => r.BizId)
            .FirstOrDefaultAsync(ct);
        var isExternalInquiryNotApplicable = await dbContext.Customers.AsNoTracking()
            .AnyAsync(c => c.Id == invitation.CustomerId
                && (c.Kind == CustomerKind.ForeignPassportOnly || c.NationalId == null), ct);
        if (!isExternalInquiryNotApplicable && report?.RawSuccess != true)
        {
            throw new PortalInvitationException("گزارش اعتباری واقعی و موفق در دسترس نیست؛ تأیید عادی مجاز نیست.");
        }

        var customer = await dbContext.Customers.AsNoTracking()
            .FirstAsync(c => c.Id == invitation.CustomerId, ct);

        invitation.Stage = approve ? PolicyVerificationStage.AgencyApproved : PolicyVerificationStage.Rejected;
        invitation.AgencyDecisionAtUtc = DateTimeOffset.UtcNow;
        invitation.AgencyDecisionByUserId = currentUserId;

        if (!approve)
        {
            policy.Status = PolicyStatus.Cancelled;

            // A policy is scheduled (installments + both commission ledgers) at wizard step 3, i.e.
            // BEFORE the agency decides at step 4 — so a rejection leaves live money rows behind.
            // They must never activate: CLAUDE.md's money rules say a slice becomes payable only on
            // full settlement, and nothing on a rejected policy is ever collected. Forfeit the
            // pending slices in the same transaction as the status change instead of leaving money
            // pending on a policy the agency refused. Already-settled/paid slices are history and are
            // never clawed back (partial default is proportional, no clawback).
            var pendingMarketerSlices = await dbContext.CommissionEntries
                .Where(c => c.PolicyId == policy.Id && c.Status == CommissionStatus.Pending)
                .ToListAsync(ct);
            foreach (var slice in pendingMarketerSlices)
            {
                slice.Status = CommissionStatus.Forfeited;
            }

            var pendingAgencySlices = await dbContext.AgencyCommissionEntries
                .Where(c => c.PolicyId == policy.Id && c.Status == CommissionStatus.Pending)
                .ToListAsync(ct);
            foreach (var slice in pendingAgencySlices)
            {
                slice.Status = CommissionStatus.Forfeited;
            }
        }

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = invitation.AgencyId,
            UserId = currentUserId,
            UserDisplayName = userDisplayName,
            EntityType = nameof(CustomerPortalInvitation),
            EntityId = invitation.Id,
            PolicyId = policy.Id,
            Action = AuditAction.PolicyVerification,
            Description = approve
                ? $"تأیید اعتبارسنجی بیمه‌نامهٔ {policy.PolicyNumber}"
                : $"رد اعتبارسنجی و لغو بیمه‌نامهٔ {policy.PolicyNumber}",
            OccurredAt = DateTimeOffset.UtcNow,
        });
        await dbContext.SaveChangesAsync(ct);

        var smsSent = false;
        if (customer.Mobile is { Length: > 0 })
        {
            var link = $"{configuration["Portal:PublicBaseUrl"]?.TrimEnd('/')}/portal/{invitation.Token}";
            try
            {
                smsSent = await smsSender.SendAsync(
                    customer.Mobile,
                    approve
                        ? $"{customer.FullName} عزیز، درخواست بیمه‌اقساطی شما تأیید شد. برای مشاهدهٔ قرارداد و پرداخت پیش‌پرداخت روی لینک زیر کلیک کنید:\n{link}"
                        : $"{customer.FullName} عزیز، درخواست بیمه‌اقساطی شما تأیید نشد. برای اطلاعات بیشتر با نمایندگی تماس بگیرید.",
                    invitation.AgencyId, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Agency-decision SMS failed for policy {PolicyId}.", policyId);
            }
        }

        return new PolicyVerificationResult(invitation, smsSent);
    }

    /// <summary>The customer accepts قوانین/قرارداد/اقساط on the portal — token-keyed, anonymous.</summary>
    public async Task<CustomerPortalInvitation> CustomerApproveAsync(string token, CancellationToken ct = default)
    {
        return await RunWithAgencyScopeAsync(token, ct, async (invitation, _) =>
        {
            EnsureInvitationNotExpired(invitation);
            if (invitation.PolicyId is null)
            {
                throw new PortalInvitationException("این لینک برای تأیید قرارداد بیمه‌نامه نیست.");
            }

            if (invitation.Stage == PolicyVerificationStage.Rejected)
            {
                throw new PortalInvitationException("درخواست بیمه‌اقساطی شما از سمت نمایندگی رد شده است.");
            }

            if (invitation.Stage != PolicyVerificationStage.AgencyApproved)
            {
                throw new PortalInvitationException("قرارداد هنوز برای تأیید شما آماده نیست.");
            }

            invitation.Stage = PolicyVerificationStage.CustomerApproved;
            invitation.CustomerApprovedAtUtc = DateTimeOffset.UtcNow;

            dbContext.AuditEntries.Add(new AuditEntry
            {
                AgencyId = invitation.AgencyId,
                UserId = invitation.CreatedByUserId,
                UserDisplayName = "پورتال مشتری",
                EntityType = nameof(CustomerPortalInvitation),
                EntityId = invitation.Id,
                PolicyId = invitation.PolicyId.Value,
                Action = AuditAction.PolicyVerification,
                Description = "تأیید قوانین و قرارداد اقساط توسط مشتری از طریق پورتال",
                OccurredAt = DateTimeOffset.UtcNow,
            });
            await dbContext.SaveChangesAsync(ct);
            return invitation;
        });
    }

    /// <summary>The chain's final hop: the customer pays the down payment online through the
    /// AGENCY's gateway (OrgSettings.PaymentProvider/AgentMerchantId — the inquiry fee went through
    /// the owner's). Records the Payment idempotently exactly like receive-down-payment (rule 24)
    /// and flips the down-payment commission slices Payable, so an online and a manual receipt land
    /// in the same state.</summary>
    public async Task<PortalPaymentResult> PayDownPaymentAsync(
        string token, string? customerIp, CancellationToken ct = default)
    {
        return await RunWithAgencyScopeAsync(token, ct, async (invitation, agencyId) =>
        {
            EnsureInvitationNotExpired(invitation);
            if (invitation.PolicyId is null)
            {
                throw new PortalInvitationException("این لینک برای پرداخت پیش‌پرداخت بیمه‌نامه نیست.");
            }

            if (invitation.Stage == PolicyVerificationStage.Completed)
            {
                throw new PortalInvitationException("پیش‌پرداخت این بیمه‌نامه قبلاً پرداخت شده است.");
            }

            if (invitation.Stage != PolicyVerificationStage.CustomerApproved)
            {
                throw new PortalInvitationException("پرداخت پیش‌پرداخت پیش از تأیید قرارداد امکان‌پذیر نیست.");
            }

            var policy = await dbContext.Policies.FirstAsync(p => p.Id == invitation.PolicyId, ct);
            if (policy.Status is not (PolicyStatus.Active or PolicyStatus.PendingConfirmation))
            {
                throw new PortalInvitationException("بیمه‌نامه لغوشده یا نهایی‌نشده و پرداخت آن پذیرفته نمی‌شود.");
            }
            var amount = invitation.DownPaymentAmountToman ?? policy.DownPayment;
            if (amount <= 0)
            {
                throw new PortalInvitationException("این بیمه‌نامه پیش‌پرداختی ندارد.");
            }

            // The agency's own gateway, not the platform's — this money lands in the agency's account.
            var settings = await dbContext.OrgSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.OrganizationId == agencyId, ct);
            var provider = settings?.PaymentProvider ?? new OrgSettings().PaymentProvider;
            var merchantId = settings?.AgentMerchantId;
            if (provider != PaymentProvider.Mock && string.IsNullOrWhiteSpace(merchantId))
            {
                throw new PortalInvitationException(
                    "درگاه پرداخت نمایندگی تنظیم نشده است؛ با نمایندگی تماس بگیرید.");
            }

            var paidOn = IranClock.Today();
            var existing = await dbContext.Payments.AsNoTracking().FirstOrDefaultAsync(
                p => p.InstallmentIdHint == policy.Id && p.PaidOn == paidOn && p.Amount == amount, ct);
            if (existing is not null)
            {
                invitation.Stage = PolicyVerificationStage.Completed;
                invitation.DownPaymentPaidAtUtc ??= DateTimeOffset.UtcNow;
                await dbContext.SaveChangesAsync(ct);
                return new PortalPaymentResult(existing.Amount, invitation.DownPaymentPaidAtUtc!.Value);
            }

            // Mock resolves inline and never redirects (no callback possible) — skip the callback
            // base resolution so a zero-config fresh install can still settle a down payment.
            // A real PSP keeps the fail-fast before any request goes out.
            var callbackUrl = provider == PaymentProvider.Mock
                ? string.Empty
                : $"{await coordinator.ResolveCallbackBaseAsync(ct)}/api/portal/{invitation.Token}/callback";
            var charge = await coordinator.ChargeAsync(
                new GatewayChargeContext(
                    provider, GatewayPurpose.DownPayment, agencyId,
                    InvitationId: invitation.Id, PolicyId: policy.Id, CustomerId: invitation.CustomerId),
                new GatewayChargeRequest(
                    // Idempotent per invitation: one charge slot per invitation, so a retry after a
                    // timed-out charge and a returning customer both resume the same pending charge.
                    invitation.Token, merchantId ?? string.Empty, amount,
                    $"پرداخت پیش‌پرداخت بیمه‌نامهٔ {policy.PolicyNumber}",
                    callbackUrl, Mobile: null, FullName: null),
                ct);

            if (charge.RequiresRedirect)
            {
                // A real PSP: nothing is settled — the PSP's browser callback finalises after verify.
                return new PortalPaymentResult(null, null, charge.RedirectUrl);
            }

            var settled = await SettleDownPaymentAsync(
                invitation, policy, charge.SettledAmountToman ?? amount, customerIp, paidOn, ct);
            return new PortalPaymentResult(settled.SettledAmount, settled.OccurredAt);
        });
    }

    /// <summary>The money-moving half of a down payment, shared verbatim by the inline (mock /
    /// one-phase) path and the PSP-callback path — Payment + audit + stage flip + commission
    /// flips. The caller's pre-check keeps it idempotent per (policy, day, method).</summary>
    public async Task<(decimal SettledAmount, DateTimeOffset OccurredAt)> SettleDownPaymentAsync(
        CustomerPortalInvitation invitation, Policy policy, decimal settledAmount,
        string? customerIp, DateOnly paidOn, CancellationToken ct)
    {
        var agencyId = invitation.AgencyId;

        // A non-positive reported amount is a protocol violation. A different positive amount is
        // equally unsafe here: this hop completes the exact down payment and must never turn a
        // partial/over capture into a settled policy balance.
        var expectedAmount = invitation.DownPaymentAmountToman ?? policy.DownPayment;
        if (settledAmount <= 0 || settledAmount != expectedAmount)
        {
            throw new PortalInvitationException("مبلغ تأییدشده با پیش‌پرداخت مورد انتظار یکسان نیست؛ پرداخت تسویه نشد.");
        }

        // Protect the one-down-payment-per-policy invariant across both the online callback and
        // the operator endpoint. The range lock is policy-scoped; a repeated portal charge returns
        // the existing payment instead of creating a second one.
        await using var paymentTx = await dbContext.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, ct);
        var existing = await dbContext.Payments.AsNoTracking().FirstOrDefaultAsync(
            p => p.InstallmentIdHint == policy.Id && p.Method == WellKnownPaymentMethods.DownPayment && !p.IsDeleted, ct);
        if (existing is not null)
        {
            var completedAt = invitation.DownPaymentPaidAtUtc ?? existing.PaidOn.ToDateTime(TimeOnly.MinValue);
            return (existing.Amount, completedAt);
        }

        var occurredAt = DateTimeOffset.UtcNow;
        var payment = new Payment
        {
            // Client-side key — the audit row below references it by Id in this same
            // SaveChanges; a database-generated key would leave the audit pointing at EF's
            // empty placeholder.
            Id = SequentialGuidGenerator.Next(),
            AgencyId = agencyId,
            CustomerId = invitation.CustomerId,
            InstallmentIdHint = policy.Id,
            Amount = settledAmount,
            PaidOn = paidOn,
            Method = WellKnownPaymentMethods.DownPayment,
            ReferenceNo = $"PORTAL-{invitation.Token[..12]}",
            MethodType = PaymentMethod.Online,
            RecordedByUserId = invitation.CreatedByUserId,
        };
        dbContext.Payments.Add(payment);

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = agencyId,
            UserId = invitation.CreatedByUserId,
            UserDisplayName = "پورتال مشتری",
            EntityType = nameof(Payment),
            EntityId = payment.Id,
            PolicyId = policy.Id,
            Action = AuditAction.PaymentRecorded,
            Description = $"پرداخت آنلاین پیش‌پرداخت بیمه‌نامهٔ {policy.PolicyNumber} ({settledAmount:N0} تومان) از طریق پورتال مشتری",
            OccurredAt = occurredAt,
            IpAddress = customerIp,
        });

        await FlipDownPaymentCommissionSlicesAsync(policy.Id, occurredAt, ct);

        invitation.Stage = PolicyVerificationStage.Completed;
        invitation.DownPaymentPaidAtUtc = occurredAt;
        await dbContext.SaveChangesAsync(ct);
        await paymentTx.CommitAsync(ct);

        return (settledAmount, occurredAt);
    }

    /// <summary>The PSP-callback half of the down-payment flow: resolves the pending charge to a
    /// business action via the coordinator, then settles exactly like the inline path. Called by
    /// the anonymous callback endpoint after the customer returns from the PSP. Returns the SPA
    /// URL the browser must be bounced to, carrying a machine-readable result.</summary>
    public async Task PostponeDownPaymentPaidOnAsync(
        Guid policyId, DateOnly paidOn, Guid currentUserId, string userDisplayName, CancellationToken ct = default)
    {
        if (!PaymentDateValidator.IsValid(paidOn))
        {
            throw new PortalInvitationException(PaymentDateValidator.ErrorMessage);
        }

        var invitation = await dbContext.CustomerPortalInvitations
            .FirstOrDefaultAsync(i => i.PolicyId == policyId && !i.IsDeleted, ct);
        var policy = await dbContext.Policies.FirstAsync(p => p.Id == policyId, ct);

        // Guard (rules 15/17): postponing makes sense only once a down payment was actually
        // received — otherwise this would return 200 having changed nothing while the audit row
        // below claimed a date change that never happened.
        var payment = await dbContext.Payments
            .FirstOrDefaultAsync(p => p.InstallmentIdHint == policyId
                && p.Method == WellKnownPaymentMethods.DownPayment && !p.IsDeleted, ct);
        if (payment is null
            && (invitation is null || invitation.DownPaymentPaidAtUtc is null))
        {
            throw new PortalInvitationException(
                "پیش‌پرداختی برای این بیمه‌نامه دریافت نشده است؛ ابتدا دریافت پیش‌پرداخت را ثبت کنید.");
        }

        if (invitation is not null)
        {
            invitation.DownPaymentPaidAtUtc = paidOn.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        }

        if (payment is not null)
        {
            payment.PaidOn = paidOn;
        }

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = policy.AgencyId,
            UserId = currentUserId,
            UserDisplayName = userDisplayName,
            EntityType = nameof(CustomerPortalInvitation),
            EntityId = invitation?.Id ?? policy.Id,
            PolicyId = policy.Id,
            Action = AuditAction.PolicyVerification,
            Description = $"تغییر تاریخ دریافت پیشپرداخت بیمه‌نامهٔ {policy.PolicyNumber}",
            OccurredAt = DateTimeOffset.UtcNow,
        });
        await dbContext.SaveChangesAsync(ct);
    }


    public async Task<string> FinalizeDownPaymentCallbackAsync(
        string token, IReadOnlyDictionary<string, string> callbackParameters,
        string? customerIp, CancellationToken ct = default)
    {
        return await RunWithAgencyScopeAsync(token, ct, async (invitation, agencyId) =>
        {
            var policy = await dbContext.Policies.FirstAsync(p => p.Id == invitation.PolicyId, ct);
            var transaction = await coordinator.ResolveCallbackTransactionAsync(
                invitation.Id, null, callbackParameters, ct);
            var data = coordinator.ReadCallback(transaction.Provider, callbackParameters);
            if (!data.SuccessFlagSet)
            {
                await coordinator.MarkCallbackFailedAsync(
                    transaction, "بازگشت از درگاه پرداخت موفق گزارش نشد.", ct);
                return PortalCallbackReturnUrl(token, "failed", "cancelled");
            }

            try
            {
                var outcome = await coordinator.VerifyAsync(transaction.Provider, transaction.GatewayReference, ct);
                await SettleDownPaymentAsync(
                    invitation, policy, outcome.SettledAmountToman, customerIp, IranClock.Today(), ct);
                return PortalCallbackReturnUrl(token, "ok", $"{outcome.SettledAmountToman:N0}");
            }
            catch (PortalInvitationException ex)
            {
                // Verify refused the payment — the row is already Failed/Expired in the database,
                // and the customer must see the Persian reason on the SPA page, not a bare error.
                return PortalCallbackReturnUrl(token, "failed", ex.Message);
            }
        });
    }

    /// <summary>Where the PSP's browser is bounced after a down payment: back onto the SPA's own
    /// /portal/{token} page with a machine-readable result the page renders. Mirrors
    /// InstallmentPaymentLinkService.PayCallbackReturnUrl.</summary>
    private string PortalCallbackReturnUrl(string token, string payState, string detail) =>
        $"{configuration["Portal:PublicBaseUrl"]?.TrimEnd('/')}/portal/{Uri.EscapeDataString(token)}" +
        $"?pay={payState}&detail={Uri.EscapeDataString(detail)}";

    /// <summary>Everything the public portal page renders for one token: base invitation info plus
    /// the contract text and the real installment schedule, which only appear once the agency has
    /// approved. Anonymous — the token is the credential.</summary>
    public async Task<PublicPortalStageInfo> GetPublicStageAsync(string token, CancellationToken ct = default)
    {
        return await RunWithAgencyScopeAsync(token, ct, async (invitation, agencyId) =>
        {
            // Same lazy expiry the plain portal lookup applies — an Expired row is immutable after.
            if (invitation.Status == PortalInvitationStatus.Pending && invitation.ExpiresAtUtc <= DateTimeOffset.UtcNow)
            {
                invitation.Status = PortalInvitationStatus.Expired;
                await dbContext.SaveChangesAsync(ct);
            }

            var displayName = await dbContext.Customers.AsNoTracking()
                .Where(c => c.Id == invitation.CustomerId)
                .Select(c => c.FullName)
                .FirstAsync(ct);

            var contractText = InstallmentContractDefaults.DefaultText;
            var policyNumber = string.Empty;
            var installments = new List<(int SeqNo, DateOnly DueDate, decimal Amount)>();

            if (invitation.PolicyId is { } policyId
                && invitation.Stage is PolicyVerificationStage.AgencyApproved
                    or PolicyVerificationStage.CustomerApproved
                    or PolicyVerificationStage.Completed)
            {
                var agencyContract = await dbContext.OrgSettings.AsNoTracking()
                    .Where(s => s.OrganizationId == agencyId)
                    .Select(s => s.InstallmentContractText)
                    .FirstOrDefaultAsync(ct);
                if (!string.IsNullOrWhiteSpace(agencyContract))
                {
                    contractText = agencyContract;
                }

                policyNumber = await dbContext.Policies.AsNoTracking()
                    .Where(p => p.Id == policyId)
                    .Select(p => p.PolicyNumber)
                    .FirstAsync(ct);

                installments = await dbContext.Installments.AsNoTracking()
                    .Where(i => i.PolicyId == policyId)
                    .OrderBy(i => i.SeqNo)
                    .Select(i => new ValueTuple<int, DateOnly, decimal>(i.SeqNo, i.DueDate, i.Amount))
                    .ToListAsync(ct);
            }

            return new PublicPortalStageInfo(invitation, agencyId, displayName, policyNumber, contractText, installments);
        });
    }

    private async Task<CustomerPortalInvitation> GetOpenInvitationAsync(Guid policyId, CancellationToken ct)
    {
        var invitation = await dbContext.CustomerPortalInvitations
            .Where(i => i.PolicyId == policyId && !i.IsDeleted)
            .OrderByDescending(i => i.BizId)
            .FirstOrDefaultAsync(ct)
            ?? throw new PortalInvitationException("برای این بیمه‌نامه فرایند اعتبارسنجی آغاز نشده است.");

        if (invitation.Stage == PolicyVerificationStage.Rejected)
        {
            throw new PortalInvitationException("اعتبارسنجی این بیمه‌نامه رد شده و بیمه‌نامه لغو شده است.");
        }

        return invitation;
    }

    /// <summary>Mirrors receive-down-payment: money in hand flips the down-payment slice of both
    /// CommissionEntry (marketer) and AgencyCommissionEntry Payable.</summary>
    private async Task FlipDownPaymentCommissionSlicesAsync(Guid policyId, DateTimeOffset occurredAt, CancellationToken ct)
    {
        var downCommissionEntry = await dbContext.CommissionEntries
            .FirstOrDefaultAsync(c => c.PolicyId == policyId && c.InstallmentId == null, ct);
        if (downCommissionEntry is { Status: CommissionStatus.Pending })
        {
            downCommissionEntry.Status = CommissionStatus.Payable;
            downCommissionEntry.EligibleAt = occurredAt;
        }

        var downAgencyEntry = await dbContext.AgencyCommissionEntries
            .FirstOrDefaultAsync(c => c.PolicyId == policyId && c.InstallmentId == null && !c.IsFullPolicySlice, ct);
        if (downAgencyEntry is { Status: CommissionStatus.Pending })
        {
            downAgencyEntry.Status = CommissionStatus.Payable;
            downAgencyEntry.EligibleAt = occurredAt;
        }
    }

    /// <summary>Identical scope pattern to PortalInvitationService.RunWithAgencyScopeAsync — the
    /// token resolves the agency through the one RLS-exempt read, then the whole unit of work runs
    /// scoped to it.</summary>
    private async Task<TResult> RunWithAgencyScopeAsync<TResult>(
        string token, CancellationToken ct, Func<CustomerPortalInvitation, Guid, Task<TResult>> work)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length is < 20 or > 43)
        {
            throw new PortalInvitationException("لینک نامعتبر است.");
        }

        var agencyId = await dbContext.PortalInvitationTokenIndex.AsNoTracking()
            .Where(t => t.Token == token)
            .Select(t => t.AgencyId)
            .FirstOrDefaultAsync(ct);

        if (agencyId == Guid.Empty)
        {
            throw new PortalInvitationException("لینک یافت نشد یا اعتبار آن به پایان رسیده است.");
        }

        var previousAgency = AgencyContext.Current;
        AgencyContext.Current = agencyId;
        try
        {
            await dbContext.Database.OpenConnectionAsync(ct);
            try
            {
                var invitation = await dbContext.CustomerPortalInvitations
                    .FirstOrDefaultAsync(i => i.Token == token, ct)
                    ?? throw new PortalInvitationException("لینک یافت نشد یا اعتبار آن به پایان رسیده است.");
                return await work(invitation, agencyId);
            }
            finally
            {
                await dbContext.Database.CloseConnectionAsync();
            }
        }
        finally
        {
            AgencyContext.Current = previousAgency;
        }
    }

    private static void EnsureInvitationNotExpired(CustomerPortalInvitation invitation)
    {
        if (invitation.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            if (invitation.Status == PortalInvitationStatus.Pending)
            {
                invitation.Status = PortalInvitationStatus.Expired;
            }
            throw new PortalInvitationException("اعتبار این لینک به پایان رسیده است.");
        }
    }

    /// <summary>The chain-start SMS: a pure status link now — the customer pays nothing through the
    /// platform (owner decision 2026-10-13, change 1), so no payment language may appear here.
    /// The same link carries the contract and the down payment after the agency approves.</summary>
    private string BuildLinkSms(string customerName, string token, int ttlHours)
    {
        var link = $"{configuration["Portal:PublicBaseUrl"]?.TrimEnd('/')}/portal/{token}";
        return
            $"{customerName} عزیز،\n" +
            "استعلام اعتباری بیمه‌اقساطی شما در حال انجام است. برای مشاهدهٔ وضعیت فرایند، روی لینک زیر کلیک کنید:\n" +
            $"{link}\n" +
            $"اعتبار لینک: {ttlHours} ساعت.";
    }

    private static decimal? RialToToman(decimal? rial) =>
        rial is null ? null : rial / 10m;

    private static string GenerateToken()
    {
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}

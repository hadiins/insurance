using Aqsat.Application.Common;
using Aqsat.Application.Sms;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Portal;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aqsat.Infrastructure.Jobs;

/// <summary>
/// docs/PHASE-1-SPEC.md §3.7, CLAUDE.md rule 25 verbatim: conditional at send time, never
/// pre-scheduled. Each daily run only fires reminders for installments whose days-until-due
/// exactly matches one of OrgSettings.ReminderDaysBefore today — an installment settled since the
/// last run simply never matches again, which is the entire cost-control mechanism (this is not an
/// optimisation, it's what keeps a ~960-installment agency from paying for ~2880 SMS a month
/// instead of ~1300).
/// </summary>
public sealed class SmsReminderJob(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    IConfiguration configuration,
    ILogger<SmsReminderJob> logger)
{
    public async Task RunAsync(CancellationToken ct = default)
    {
        List<Guid> agencyIds;
        using (var scope = scopeFactory.CreateScope())
        {
            var catalog = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            agencyIds = await catalog.Organizations
                .AsNoTracking()
                .Where(o => o.Level == OrganizationLevel.Agency)
                .Select(o => o.Id)
                .ToListAsync(ct);
        }

        var today = IranClock.Today(timeProvider);

        // One scope (and one DbContext/connection) per agency, run in parallel. A single sequential
        // loop over every agency is the wall-clock and memory failure mode at 60k tenants: one slow
        // agency, one oversized result set, or one provider timeout held up every other agency.
        // Failures are isolated per agency and the rest of the run continues.
        var maxParallel = Math.Clamp(
            configuration.GetValue("Sms:ReminderMaxParallelAgencies", 4), 1, 32);

        await Parallel.ForEachAsync(
            agencyIds,
            new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = ct },
            async (agencyId, token) =>
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var smsSender = scope.ServiceProvider.GetRequiredService<ISmsSender>();
                    var paymentLinkService = scope.ServiceProvider.GetRequiredService<InstallmentPaymentLinkService>();

                    // Scoped, restored for this agency: the interceptor re-stamps the session
                    // context when the ambient agency changes, and disposal guarantees a later
                    // iteration never inherits a stale agency.
                    using var agencyScope = AgencyContext.BeginScope(agencyId);

                    await RunForAgencyAsync(agencyId, today, dbContext, smsSender, paymentLinkService, token);
                    await SendMarketerDigestsAsync(agencyId, today, dbContext, smsSender, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex,
                        "Reminder run failed for agency {AgencyId}; remaining agencies continue.", agencyId);
                }
            });
    }

    private async Task RunForAgencyAsync(
        Guid agencyId,
        DateOnly today,
        AppDbContext dbContext,
        ISmsSender smsSender,
        InstallmentPaymentLinkService paymentLinkService,
        CancellationToken ct)
    {
            var orgSettings = await dbContext.OrgSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.OrganizationId == agencyId, ct);
            var offsets = ParseOffsets(orgSettings?.ReminderDaysBefore ?? "7,3,0");
            if (offsets.Count == 0)
            {
                return;
            }

            var customBody = await dbContext.SmsTemplates.AsNoTracking()
                .Where(t => t.Key == InstallmentReminderTemplate.Key)
                .Select(t => t.Body)
                .FirstOrDefaultAsync(ct);

            // ONE query for the whole day, not "load everything with Include, then a separate
            // query per installment" (the N+1 the old loop had via the per-installment
            // alreadySent check). Project straight into what the SMS needs, so a ~960-installment
            // agency stops loading full Policy+Customer graphs it never reads.
            var todayDayNumber = today.DayNumber;
            var maxOffset = offsets.Max();

            // DayNumber is not translatable for DateOnly on SQL Server, and the bound is more useful
            // as real dates anyway: a range on the column itself is sargable, so SQL Server can seek
            // the (AgencyId, Status, DueDate) index instead of scanning every unsettled installment
            // the agency has ever had. The old query stopped only at the UPPER bound, so every
            // overdue installment since day one was materialized on every nightly run.
            var latestRelevantDue = today.AddDays(maxOffset);

            // Catch-up is for a host that was down or a failed send, not for resurrecting
            // year-old arrears. Bounded by config so the per-agency result set stays proportional
            // to a month of installments, not to the agency's whole history.
            var catchUpDays = Math.Clamp(
                configuration.GetValue("Sms:ReminderCatchUpDays", 30), 0, 120);
            var earliestRelevantDue = today.AddDays(-catchUpDays);

            var candidates = await dbContext.Installments
                .AsNoTracking()
                .Where(i => i.Status != InstallmentStatus.Settled
                            && i.Policy.Status != PolicyStatus.Cancelled
                            && i.DueDate >= earliestRelevantDue
                            && i.DueDate <= latestRelevantDue)
                .Select(i => new
                {
                    i.Id,
                    i.SeqNo,
                    i.Balance,
                    i.DueDate,
                    PolicyNumber = i.Policy.PolicyNumber,
                    CustomerId = i.Policy.CustomerId,
                    Mobile = i.Policy.Customer.Mobile,
                    CustomerFirstName = i.Policy.Customer.FirstName,
                    CustomerLastName = i.Policy.Customer.LastName,
                    CustomerFullName = i.Policy.Customer.FullName,
                    VehicleType = i.Policy.Vehicle != null ? i.Policy.Vehicle.VehicleType : null,
                    VehicleMake = i.Policy.Vehicle != null ? i.Policy.Vehicle.Make : null,
                    VehicleModel = i.Policy.Vehicle != null ? i.Policy.Vehicle.Model : null,
                })
                .ToListAsync(ct);

            // The whole day's "already sent" set in ONE round trip, instead of one EXISTS query
            // per candidate installment. Bounded by OffsetDays + recency rather than an IN-list of
            // every candidate id: a given (installment, offset) pair can only ever match on ONE
            // calendar day (the offset is derived from the immutable DueDate minus today), so any
            // log for a current offset is at most a day or two old — an old row can never be the
            // one that suppresses today's send. This also keeps the statement well under SQL
            // Server's 2100-parameter limit for a large agency.
            // SentAt is a DateTimeOffset, so the recency floor is the START of that Iranian day in
            // UTC — inclusive, so a log written at 00:05 Tehran time is never excluded by rounding.
            // The lookback must cover every offset that can suppress a send for an installment
            // inside the catch-up window, otherwise a reminder sent 20 days ago is invisible and the
            // same catch-up SMS is paid for again.
            var lookbackDays = Math.Max(Math.Max(offsets.DefaultIfEmpty(0).Max(), 14), catchUpDays) + 2;
            var oldestRelevantUtc = new DateTimeOffset(
                today.AddDays(-lookbackDays).ToDateTime(TimeOnly.MinValue), IranClock.Offset);
            var existingInstallmentLogs = await dbContext.ReminderLogs.AsNoTracking()
                .Where(r => r.InstallmentId != null
                            && r.RecipientType == ReminderRecipientType.Customer
                            && offsets.Contains(r.OffsetDays)
                            && r.SentAt >= oldestRelevantUtc)
                .Select(r => new { r.InstallmentId, r.OffsetDays, r.Status })
                .ToListAsync(ct);
            var alreadySent = existingInstallmentLogs
                .Where(r => r.InstallmentId.HasValue && r.Status == ReminderSendStatus.Sent)
                .GroupBy(r => r.InstallmentId!.Value)
                .ToDictionary(
                    g => g.Key,
                    g => (HashSet<int>)g.Select(x => x.OffsetDays).ToHashSet());
            var failedInstallmentOffsets = existingInstallmentLogs
                .Where(r => r.InstallmentId.HasValue && r.Status == ReminderSendStatus.Failed)
                .Select(r => (r.InstallmentId!.Value, r.OffsetDays))
                .ToHashSet();

            foreach (var installment in candidates)
            {
                var daysUntilDue = installment.DueDate.DayNumber - todayDayNumber;
                var sentOffsets = alreadySent.TryGetValue(installment.Id, out var found)
                    ? found
                    : [];

                // Normally the exact configured offset, on exactly that day. But "exactly" made the
                // reminder fragile: if the host was down, a deploy skipped a run, or the send itself
                // failed, that day passed and the customer was never reminded about that offset
                // again — silently. So when today is PAST a configured offset, the smallest
                // already-passed offset that was never sent is sent now, as a single catch-up.
                // Cost stays bounded: idempotency is still keyed on (installment, offset), so each
                // missed reminder costs at most one catch-up SMS and can never repeat.
                // Selection lives in ReminderOffsetSelector (same file) so "nothing to send" is
                // `null` and can never collide with a REAL offset again: `0` is a configured offset
                // (the default "7,3,0" reminds ON the due date), so the old
                // `DefaultIfEmpty().Min()` + `if (missed == 0) continue;` silently dropped the
                // due-date reminder whenever that day was missed.
                var offset = ReminderOffsetSelector.SelectReminderOffset(daysUntilDue, offsets, sentOffsets);
                if (offset is null)
                {
                    continue;
                }

                var mobile = installment.Mobile;
                if (string.IsNullOrWhiteSpace(mobile))
                {
                    continue;
                }

                // The online-payment link rides the reminder when the agency has opted into the
                // customer portal. A failure to mint the link must never cost the customer their
                // reminder — degrade to a plain-text reminder and log it (rule 15).
                string? paymentLink = null;
                if (orgSettings?.CustomerPortalEnabled == true)
                {
                    try
                    {
                        var link = await paymentLinkService.EnsureLinkAsync(
                            installment.CustomerId, Guid.Empty, ct);
                        paymentLink = $"{configuration["Portal:PublicBaseUrl"]?.TrimEnd('/')}/pay/{link.Token}";
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex,
                            "Failed to ensure payment link for customer {CustomerId}; reminder goes out without a link.",
                            installment.CustomerId);
                    }
                }

                var text = InstallmentReminderTemplate.Render(
                    installment.PolicyNumber, installment.SeqNo, installment.Balance,
                    installment.DueDate, customBody, paymentLink,
                    PersonName.Display(installment.CustomerFirstName, installment.CustomerLastName, installment.CustomerFullName),
                    SmsTemplatePlaceholders.VehicleTypeOrModel(
                        installment.VehicleType, installment.VehicleMake, installment.VehicleModel));
                var sent = await smsSender.SendAsync(mobile, text, agencyId, ct);

                var existingFailed = failedInstallmentOffsets.Contains((installment.Id, offset.Value))
                    ? await dbContext.ReminderLogs.FirstOrDefaultAsync(
                        r => r.InstallmentId == installment.Id
                             && r.OffsetDays == offset.Value
                             && r.RecipientType == ReminderRecipientType.Customer, ct)
                    : null;
                if (existingFailed is not null)
                {
                    existingFailed.Mobile = mobile;
                    existingFailed.Status = sent ? ReminderSendStatus.Sent : ReminderSendStatus.Failed;
                    existingFailed.SentAt = DateTimeOffset.UtcNow;
                }
                else
                {
                    dbContext.ReminderLogs.Add(new ReminderLog
                    {
                        AgencyId = agencyId,
                        InstallmentId = installment.Id,
                        RecipientType = ReminderRecipientType.Customer,
                        Mobile = mobile,
                        OffsetDays = offset.Value,
                        TemplateKey = InstallmentReminderTemplate.Key,
                        Channel = ReminderChannel.Sms,
                        Status = sent ? ReminderSendStatus.Sent : ReminderSendStatus.Failed,
                        SentAt = DateTimeOffset.UtcNow,
                    });
                }

                // Persist THIS reminder before sending the next one. The old code accumulated every
                // agency's reminders in one pending batch and saved once at the end: a single duplicate
                // (installment, offset) then rolled the whole batch back, and the catch below detached
                // the entire batch — silently erasing the log of SMS messages that had already been
                // sent and paid for. Each log is its own unit of work now, so a duplicate costs only
                // its own row, exactly as a race elsewhere in this codebase is handled.
                try
                {
                    await dbContext.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex) when (SqlExceptionHelper.IsDuplicateKey(ex))
                {
                    // Duplicate = success (the unique index caught a concurrent run or the manual-send
                    // endpoint). Detach ONLY this one entry; nothing else is pending anymore.
                    dbContext.ChangeTracker.Clear();
                }
            }

            // Deferred down-payment reminders (owner decision 2026-11-02) — the same
            // conditional-at-send-time shape as the installment loop above, applied to the PROMISED
            // down-payment date: only Active policies whose DownPaymentDueDate matches a configured
            // offset today, that have NOT received the payment yet (checked here at send time — the
            // customer may have paid between generation and this run, rule 25), and only once per
            // offset. A policy has a single DP promise, so the dedupe key is (policy, offset) —
            // ReminderLog.PolicyId, the third anchor next to InstallmentId/RenewalWatchId.
            var dpCustomBody = await dbContext.SmsTemplates.AsNoTracking()
                .Where(t => t.Key == DownPaymentReminderTemplate.Key)
                .Select(t => t.Body)
                .FirstOrDefaultAsync(ct);

            // One round trip for the whole "already received" set: one DP payment per policy, so
            // this is bounded by the agency's deferred-DP population, not by installment count.
            var receivedPolicyIds = (await dbContext.Payments.AsNoTracking()
                    .Where(p => p.Method == WellKnownPaymentMethods.DownPayment && !p.IsDeleted)
                    .Select(p => p.InstallmentIdHint)
                    .ToListAsync(ct))
                .ToHashSet();

            var dpCandidates = await dbContext.Policies.AsNoTracking()
                .Where(p => !p.IsDeleted
                    && p.Status == PolicyStatus.Active
                    && p.DownPaymentDueDate != null
                    && p.DownPayment > 0
                    && p.DownPaymentDueDate >= earliestRelevantDue
                    && p.DownPaymentDueDate <= latestRelevantDue)
                .Select(p => new
                {
                    p.Id,
                    p.CustomerId,
                    p.PolicyNumber,
                    Amount = p.DownPayment,
                    DueDate = p.DownPaymentDueDate!.Value,
                    Mobile = p.Customer.Mobile,
                    CustomerFirstName = p.Customer.FirstName,
                    CustomerLastName = p.Customer.LastName,
                    CustomerFullName = p.Customer.FullName,
                    VehicleType = p.Vehicle != null ? p.Vehicle.VehicleType : null,
                    VehicleMake = p.Vehicle != null ? p.Vehicle.Make : null,
                    VehicleModel = p.Vehicle != null ? p.Vehicle.Model : null,
                })
                .ToListAsync(ct);

            var dpExistingLogs = await dbContext.ReminderLogs.AsNoTracking()
                .Where(r => r.PolicyId != null
                            && r.RecipientType == ReminderRecipientType.Customer
                            && r.TemplateKey == DownPaymentReminderTemplate.Key
                            && offsets.Contains(r.OffsetDays)
                            && r.SentAt >= oldestRelevantUtc)
                .Select(r => new { r.PolicyId, r.OffsetDays, r.Status })
                .ToListAsync(ct);
            var dpSent = dpExistingLogs
                .Where(r => r.PolicyId.HasValue && r.Status == ReminderSendStatus.Sent)
                .GroupBy(r => r.PolicyId!.Value)
                .ToDictionary(
                    g => g.Key,
                    g => (HashSet<int>)g.Select(x => x.OffsetDays).ToHashSet());
            var dpFailedOffsets = dpExistingLogs
                .Where(r => r.PolicyId.HasValue && r.Status == ReminderSendStatus.Failed)
                .Select(r => (r.PolicyId!.Value, r.OffsetDays))
                .ToHashSet();

            foreach (var dp in dpCandidates)
            {
                // Rule 25 verbatim, applied to the DP: paid since the last run → never matches again.
                if (receivedPolicyIds.Contains(dp.Id))
                {
                    continue;
                }

                var daysUntilDue = dp.DueDate.DayNumber - todayDayNumber;
                var sentOffsets = dpSent.TryGetValue(dp.Id, out var found)
                    ? found
                    : [];
                var offset = ReminderOffsetSelector.SelectReminderOffset(daysUntilDue, offsets, sentOffsets);
                if (offset is null)
                {
                    continue;
                }

                var mobile = dp.Mobile;
                if (string.IsNullOrWhiteSpace(mobile))
                {
                    continue;
                }

                // Same portal-link degradation as the installment reminder: minting the link must
                // never cost the customer their reminder (rule 15).
                string? paymentLink = null;
                if (orgSettings?.CustomerPortalEnabled == true)
                {
                    try
                    {
                        var link = await paymentLinkService.EnsureLinkAsync(
                            dp.CustomerId, Guid.Empty, ct);
                        paymentLink = $"{configuration["Portal:PublicBaseUrl"]?.TrimEnd('/')}/pay/{link.Token}";
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex,
                            "Failed to ensure payment link for customer {CustomerId} (DP reminder); reminder goes out without a link.",
                            dp.CustomerId);
                    }
                }

                var text = DownPaymentReminderTemplate.Render(
                    dp.PolicyNumber, dp.Amount, dp.DueDate, dpCustomBody, paymentLink,
                    PersonName.Display(dp.CustomerFirstName, dp.CustomerLastName, dp.CustomerFullName),
                    SmsTemplatePlaceholders.VehicleTypeOrModel(dp.VehicleType, dp.VehicleMake, dp.VehicleModel));
                var sent = await smsSender.SendAsync(mobile, text, agencyId, ct);

                var existingFailedDp = dpFailedOffsets.Contains((dp.Id, offset.Value))
                    ? await dbContext.ReminderLogs.FirstOrDefaultAsync(
                        r => r.PolicyId == dp.Id
                             && r.InstallmentId == null
                             && r.OffsetDays == offset.Value
                             && r.RecipientType == ReminderRecipientType.Customer, ct)
                    : null;
                if (existingFailedDp is not null)
                {
                    existingFailedDp.Mobile = mobile;
                    existingFailedDp.Status = sent ? ReminderSendStatus.Sent : ReminderSendStatus.Failed;
                    existingFailedDp.SentAt = DateTimeOffset.UtcNow;
                }
                else
                {
                    dbContext.ReminderLogs.Add(new ReminderLog
                    {
                        AgencyId = agencyId,
                        PolicyId = dp.Id,
                        RecipientType = ReminderRecipientType.Customer,
                        Mobile = mobile,
                        OffsetDays = offset.Value,
                        TemplateKey = DownPaymentReminderTemplate.Key,
                        Channel = ReminderChannel.Sms,
                        Status = sent ? ReminderSendStatus.Sent : ReminderSendStatus.Failed,
                        SentAt = DateTimeOffset.UtcNow,
                    });
                }

                // Per-reminder commit, same as the installment loop: a duplicate (policy, offset)
                // costs only its own row, never the whole day's batch.
                try
                {
                    await dbContext.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex) when (SqlExceptionHelper.IsDuplicateKey(ex))
                {
                    dbContext.ChangeTracker.Clear();
                }
            }

            // No trailing batch save: every reminder above committed its own log inside the loop.
            // This final Clear just drops the read-only projections' tracker entries.
            dbContext.ChangeTracker.Clear();
    }

    /// <summary>Marketer digest (niaz: SMS "to customers and to marketers"): the overdue-installment
    /// COUNT of the marketer's own policies (status only, never amounts: CLAUDE.md marketer access)
    /// plus their payable commission. Opt-in via OrgSettings.MarketerDigestIntervalDays, computed at
    /// send time, and sent only when there is something to report (rule 25's cost logic).</summary>
    private static async Task SendMarketerDigestsAsync(
        Guid agencyId, DateOnly today, AppDbContext dbContext, ISmsSender smsSender, CancellationToken ct)
    {
        var interval = await dbContext.OrgSettings.AsNoTracking()
            .Where(s => s.OrganizationId == agencyId)
            .Select(s => s.MarketerDigestIntervalDays)
            .FirstOrDefaultAsync(ct);
        if (interval <= 0)
        {
            return;
        }

        var marketers = await dbContext.Marketers.AsNoTracking()
            .Where(m => m.IsActive)
            .Select(m => new { m.Id, m.FullName, m.Mobile })
            .ToListAsync(ct);
        if (marketers.Count == 0)
        {
            return;
        }

        var overdue = await dbContext.Installments.AsNoTracking()
            .Where(i => i.Status != InstallmentStatus.Settled
                && i.DueDate < today
                && i.Policy.Status != PolicyStatus.Cancelled
                && i.Policy.MarketerId != null)
            .GroupBy(i => i.Policy.MarketerId!.Value)
            .Select(g => new { MarketerId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.MarketerId, x => x.Count, ct);

        var payable = await dbContext.CommissionEntries.AsNoTracking()
            .Where(c => c.Status == CommissionStatus.Payable)
            .GroupBy(c => c.MarketerId)
            .Select(g => new { MarketerId = g.Key, Amount = g.Sum(c => c.Amount) })
            .ToDictionaryAsync(x => x.MarketerId, x => x.Amount, ct);

        // Blocked: a successful digest inside the interval, or any attempt today (the unique
        // (marketer, day) key allows one row per day; a failed one is retried tomorrow).
        var firstBlockedDay = today.AddDays(1 - interval);
        var blocked = (await dbContext.ReminderLogs.AsNoTracking()
                .Where(r => r.MarketerId != null
                    && r.DigestDate >= firstBlockedDay
                    && (r.Status == ReminderSendStatus.Sent || r.DigestDate == today))
                .Select(r => r.MarketerId!.Value)
                .ToListAsync(ct))
            .ToHashSet();

        var customBody = await dbContext.SmsTemplates.AsNoTracking()
            .Where(t => t.Key == MarketerDigestTemplate.Key)
            .Select(t => t.Body)
            .FirstOrDefaultAsync(ct);

        foreach (var marketer in marketers)
        {
            var overdueCount = overdue.GetValueOrDefault(marketer.Id);
            var payableAmount = payable.GetValueOrDefault(marketer.Id);
            if ((overdueCount == 0 && payableAmount <= 0)
                || blocked.Contains(marketer.Id)
                || string.IsNullOrWhiteSpace(marketer.Mobile))
            {
                continue;
            }

            var text = MarketerDigestTemplate.Render(marketer.FullName, overdueCount, payableAmount, customBody);
            var sent = await smsSender.SendAsync(marketer.Mobile, text, agencyId, ct);

            dbContext.ReminderLogs.Add(new ReminderLog
            {
                AgencyId = agencyId,
                MarketerId = marketer.Id,
                DigestDate = today,
                RecipientType = ReminderRecipientType.Marketer,
                Mobile = marketer.Mobile,
                OffsetDays = 0,
                TemplateKey = MarketerDigestTemplate.Key,
                Channel = ReminderChannel.Sms,
                Status = sent ? ReminderSendStatus.Sent : ReminderSendStatus.Failed,
                SentAt = DateTimeOffset.UtcNow,
            });

            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (SqlExceptionHelper.IsDuplicateKey(ex))
            {
                dbContext.ChangeTracker.Clear();
            }
        }

        dbContext.ChangeTracker.Clear();
    }

    private static HashSet<int> ParseOffsets(string reminderDaysBefore) =>
        reminderDaysBefore
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s, out var value) ? (int?)value : null)
            .Where(v => v.HasValue)
            .Select(v => v!.Value)
            .ToHashSet();
}

/// <summary>{PolicyNumber}/{SeqNo}/{Balance}/{DueDate}/{PaymentLink} placeholders — an agency's own
/// SmsTemplate row (Key = installment-reminder-v1) overrides DefaultBody; absence of a row falls
/// back to it, so customizing a template is optional, never required for sending to keep working.
/// {PaymentLink} is only replaced when the reminder carried a link (agency portal enabled); a
/// template without the placeholder simply never shows one.</summary>
public static class InstallmentReminderTemplate
{
    public const string Key = "installment-reminder-v1";

    public const string DefaultBody =
        "بیمه‌گذار گرامی، قسط شمارهٔ {SeqNo} بیمه‌نامهٔ {PolicyNumber} به مبلغ {Balance} تومان تا تاریخ {DueDate} سررسید دارد.";

    public static string Render(
        string policyNumber, int seqNo, decimal balance, DateOnly dueDate,
        string? customBody = null, string? paymentLink = null,
        string? customerName = null, string? vehicleType = null)
    {
        var rendered = (customBody ?? DefaultBody)
            .Replace("{PolicyNumber}", PersianText.ToPersianDigits(policyNumber))
            .Replace("{SeqNo}", PersianText.ToPersianDigits(seqNo.ToString()))
            .Replace("{Balance}", PersianText.ToPersianDigits(balance.ToString("N0")))
            // Jalali + Persian digits, NOT the old invariant "yyyy-MM-dd": the customer was being
            // texted a Gregorian date with Latin digits, which no other surface of this product shows.
            .Replace("{DueDate}", PersianText.JalaliDate(dueDate));

        var body = SmsTemplatePlaceholders.Apply(rendered, customerName, vehicleType);

        if (paymentLink is null)
        {
            return body;
        }

        // The default body carries no {PaymentLink} slot (it must stay valid for agencies with the
        // portal off), so the link is appended as its own line; a custom template that already has
        // the placeholder gets it substituted in place instead.
        return body.Contains("{PaymentLink}")
            ? body.Replace("{PaymentLink}", paymentLink)
            : $"{body}\nپرداخت آنلاین: {paymentLink}";
    }
}

/// <summary>{MarketerName}/{OverdueCount}/{PayableCommission}. Overdue is a count only: a marketer
/// may see their customers' overdue status, never amounts.</summary>
public static class MarketerDigestTemplate
{
    public const string Key = "marketer-digest-v1";

    public const string DefaultBody =
        "بازاریاب گرامی {MarketerName}، اقساط معوق مشتریان معرفی‌شدهٔ شما: {OverdueCount} مورد. پورسانت قابل پرداخت شما: {PayableCommission} تومان.";

    public static string Render(string marketerName, int overdueCount, decimal payableCommission, string? customBody = null) =>
        (customBody ?? DefaultBody)
            .Replace("{MarketerName}", marketerName.Trim())
            .Replace("{OverdueCount}", PersianText.ToPersianDigits(overdueCount.ToString()))
            .Replace("{PayableCommission}", PersianText.ToPersianDigits(payableCommission.ToString("N0")));
}

/// <summary>{PolicyNumber}/{Amount}/{DueDate}/{PaymentLink} placeholders — same contract as
/// <see cref="InstallmentReminderTemplate"/> but for the DEFERRED down payment's promised date
/// (owner decision 2026-11-02). Key = down-payment-reminder-v1; an agency's own SmsTemplate row
/// overrides DefaultBody, absence falls back to it.</summary>
public static class DownPaymentReminderTemplate
{
    public const string Key = "down-payment-reminder-v1";

    public const string DefaultBody =
        "بیمه‌گذار گرامی، پیش‌پرداخت بیمه‌نامهٔ {PolicyNumber} به مبلغ {Amount} تومان تا تاریخ {DueDate} برای پرداخت وعده داده شده است.";

    public static string Render(
        string policyNumber, decimal amount, DateOnly dueDate,
        string? customBody = null, string? paymentLink = null,
        string? customerName = null, string? vehicleType = null)
    {
        var rendered = (customBody ?? DefaultBody)
            .Replace("{PolicyNumber}", PersianText.ToPersianDigits(policyNumber))
            .Replace("{Amount}", PersianText.ToPersianDigits(amount.ToString("N0")))
            .Replace("{DueDate}", PersianText.JalaliDate(dueDate));

        var body = SmsTemplatePlaceholders.Apply(rendered, customerName, vehicleType);

        if (paymentLink is null)
        {
            return body;
        }

        return body.Contains("{PaymentLink}")
            ? body.Replace("{PaymentLink}", paymentLink)
            : $"{body}\nپرداخت آنلاین: {paymentLink}";
    }
}

/// <summary>
/// Pure offset selection for <see cref="SmsReminderJob"/> (extracted so it is unit-testable and so
/// "nothing to send" has an unambiguous representation). The bug this replaces: the selector used
/// <c>DefaultIfEmpty().Min()</c> and then treated <c>0</c> as "nothing missed" — but <c>0</c> is a
/// real configured offset (the default <c>"7,3,0"</c> reminds ON the due date), so a missed
/// due-date reminder, and the all-offsets-missed catch-up, were skipped forever.
/// </summary>
public static class ReminderOffsetSelector
{
    /// <summary>
    /// The offset to send today, or <c>null</c> when this installment has nothing due:
    /// <list type="bullet">
    /// <item>today exactly matches a configured offset and it was not sent yet → that offset;</item>
    /// <item>today matches a configured offset that WAS sent → null (idempotent, no second SMS);</item>
    /// <item>today is past a configured offset → the smallest already-passed offset never sent
    /// (a single catch-up; <c>0</c> included, which is the due-date reminder);</item>
    /// <item>today is before every configured offset → null (nothing is due yet).</item>
    /// </list>
    /// </summary>
    public static int? SelectReminderOffset(
        int daysUntilDue, IReadOnlyCollection<int> offsets, IReadOnlySet<int> sentOffsets)
    {
        if (offsets.Contains(daysUntilDue))
        {
            return sentOffsets.Contains(daysUntilDue) ? null : daysUntilDue;
        }

        // `Select(o => (int?)o)` is what makes an empty sequence yield null instead of 0 — the
        // whole point of this extraction.
        return offsets
            .Where(o => o > daysUntilDue && !sentOffsets.Contains(o))
            .Select(o => (int?)o)
            .Min();
    }
}

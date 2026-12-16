using Aqsat.Application.Common;
using Aqsat.Application.Sms;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Aqsat.Infrastructure.Renewals;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Infrastructure.Jobs;

/// <summary>
/// docs/TASKS.md Task 16 (niaz #4), docs/PHASE-1-SPEC.md §2.9. Two responsibilities, run daily:
/// (1) auto-create a RenewalWatch as one of the agency's own policies approaches EndDate, and
/// (2) fire the reminder — to the customer AND their marketer — exactly on the day
/// daysUntilExpiry == NotifyDaysBefore, the same conditional-at-send-time idea SmsReminderJob uses
/// for installments (CLAUDE.md rule 25).
/// </summary>
public sealed class RenewalWatchJob(AppDbContext dbContext, ISmsSender smsSender, TimeProvider timeProvider)
{
    public async Task RunAsync(CancellationToken ct = default)
    {
        var agencyIds = await dbContext.Organizations
            .AsNoTracking()
            .Where(o => o.Level == OrganizationLevel.Agency)
            .Select(o => o.Id)
            .ToListAsync(ct);

        var today = IranClock.Today(timeProvider);

        foreach (var agencyId in agencyIds)
        {
            using var _ = AgencyContext.BeginScope(agencyId);

            await CreateAutoWatchesAsync(agencyId, today, ct);
            await SendDueRemindersAsync(agencyId, today, ct);

            dbContext.ChangeTracker.Clear();
        }
    }

    /// <summary>Same helper the list endpoint calls on every page load — a daily job alone is not
    /// a reliable trigger on shared hosting (idle app pools skip it), and policies that slipped past
    /// their end date while it was not running used to be excluded forever.</summary>
    private Task CreateAutoWatchesAsync(Guid agencyId, DateOnly today, CancellationToken ct) =>
        RenewalAutoWatch.EnsureAsync(dbContext, agencyId, today, ct);


    private async Task SendDueRemindersAsync(Guid agencyId, DateOnly today, CancellationToken ct)
    {
        var customBodies = await dbContext.SmsTemplates.AsNoTracking()
            .Where(t => t.Key == RenewalReminderTemplate.CustomerKey || t.Key == RenewalReminderTemplate.MarketerKey)
            .ToDictionaryAsync(t => t.Key, t => t.Body, ct);

        var candidates = await dbContext.RenewalWatches
            .Where(w => (w.Status == RenewalWatchStatus.Watching || w.Status == RenewalWatchStatus.Notified)
                && (w.PolicyId == null || w.Policy!.Status != PolicyStatus.Cancelled))
            .Include(w => w.Customer)
            .Include(w => w.Marketer)
            .Include(w => w.InsuranceLine)
            .Include(w => w.Policy)
                .ThenInclude(p => p!.Vehicle)
            .ToListAsync(ct);

        foreach (var watch in candidates)
        {
            var daysUntilExpiry = watch.CurrentExpiryDate.DayNumber - today.DayNumber;
            if (!IsReminderDay(daysUntilExpiry, watch.NotifyDaysBefore))
            {
                continue;
            }

            var customerMobile = watch.Customer?.Mobile ?? watch.ProspectMobile;
            if (!string.IsNullOrWhiteSpace(customerMobile))
            {
                await SendIfNotAlreadySentAsync(
                    agencyId, watch, daysUntilExpiry, ReminderRecipientType.Customer, customerMobile,
                    customBodies.GetValueOrDefault(RenewalReminderTemplate.CustomerKey), ct);
            }

            if (watch.Marketer is { Mobile: var marketerMobile } && !string.IsNullOrWhiteSpace(marketerMobile))
            {
                await SendIfNotAlreadySentAsync(
                    agencyId, watch, daysUntilExpiry, ReminderRecipientType.Marketer, marketerMobile,
                    customBodies.GetValueOrDefault(RenewalReminderTemplate.MarketerKey), ct);
            }

            if (watch.Status == RenewalWatchStatus.Watching)
            {
                watch.Status = RenewalWatchStatus.Notified;
            }
        }

        if (candidates.Count > 0)
        {
            await SaveIgnoringDuplicatesAsync(ct);
        }
    }

    private async Task SendIfNotAlreadySentAsync(
        Guid agencyId, RenewalWatch watch, int offsetDays, ReminderRecipientType recipientType, string mobile,
        string? customBody, CancellationToken ct)
    {
        var alreadySent = await dbContext.ReminderLogs.AsNoTracking().AnyAsync(
            r => r.RenewalWatchId == watch.Id && r.OffsetDays == offsetDays && r.RecipientType == recipientType, ct);
        if (alreadySent)
        {
            return;
        }

        var customerName = watch.Customer is { } customer
            ? PersonName.Display(customer.FirstName, customer.LastName, customer.FullName)
            : watch.ProspectName;
        var vehicle = watch.Policy?.Vehicle;
        var text = RenewalReminderTemplate.Render(
            recipientType, watch.InsuranceLine?.NameFa, watch.CurrentExpiryDate, customBody,
            customerName, SmsTemplatePlaceholders.VehicleTypeOrModel(vehicle?.VehicleType, vehicle?.Make, vehicle?.Model));
        var sent = await smsSender.SendAsync(mobile, text, agencyId, ct);

        dbContext.ReminderLogs.Add(new ReminderLog
        {
            AgencyId = agencyId,
            RenewalWatchId = watch.Id,
            RecipientType = recipientType,
            Mobile = mobile,
            OffsetDays = offsetDays,
            TemplateKey = RenewalReminderTemplate.Key,
            Channel = ReminderChannel.Sms,
            Status = sent ? ReminderSendStatus.Sent : ReminderSendStatus.Failed,
            SentAt = DateTimeOffset.UtcNow,
        });
    }

    /// <summary>The fixed reminder ladder (30, 15 and 7 days before expiry) on top of the watch's
    /// own NotifyDaysBefore. Only the rungs at or below that lead time fire, so a watch set to
    /// notify 10 days out still gets the 7-day nudge but never a 30-day one it was not set up for.
    /// ReminderLog is keyed by OffsetDays, so each rung sends at most once.</summary>
    public static readonly int[] ReminderLadderDays = [30, 15, 7];

    public static bool IsReminderDay(int daysUntilExpiry, int notifyDaysBefore) =>
        daysUntilExpiry == notifyDaysBefore
        || (daysUntilExpiry < notifyDaysBefore && ReminderLadderDays.Contains(daysUntilExpiry));

    private async Task SaveIgnoringDuplicatesAsync(CancellationToken ct)
    {
        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (SqlExceptionHelper.IsDuplicateKey(ex))
        {
            // Same "duplicate = success" idempotency as SmsReminderJob — a concurrent run already
            // won the unique-index race.
            foreach (var entry in dbContext.ChangeTracker.Entries().Where(e => e.State != EntityState.Unchanged).ToList())
            {
                entry.State = EntityState.Detached;
            }
        }
    }
}

/// <summary>Two separately editable SmsTemplate keys (customer/marketer get different wording,
/// docs/PHASE-1-SPEC.md niaz #6/#13 — "to customers and to marketers"), both {LineName}/{ExpiryDate}
/// placeholders. ReminderLog.TemplateKey stays the single Key constant below regardless of which
/// SmsTemplate row rendered it — that field identifies the render function for dedup, not the
/// customized text.</summary>
public static class RenewalReminderTemplate
{
    public const string Key = "renewal-reminder-v1";

    public const string CustomerKey = "renewal-reminder-customer-v1";
    public const string MarketerKey = "renewal-reminder-marketer-v1";

    public const string CustomerDefaultBody = "بیمه‌گذار گرامی، بیمهٔ {LineName} شما تا تاریخ {ExpiryDate} سررسید تمدید دارد.";
    public const string MarketerDefaultBody = "بازاریاب گرامی، بیمهٔ {LineName} یکی از مشتریان معرفی‌شدهٔ شما تا تاریخ {ExpiryDate} سررسید تمدید دارد.";

    public static string Render(
        ReminderRecipientType recipientType, string? lineNameFa, DateOnly expiryDate,
        string? customBody = null, string? customerName = null, string? vehicleType = null)
    {
        var body = customBody ?? (recipientType == ReminderRecipientType.Marketer ? MarketerDefaultBody : CustomerDefaultBody);
        var rendered = body
            .Replace("{LineName}", lineNameFa)
            // Jalali + Persian digits, matching InstallmentReminderTemplate and every other
            // customer-facing surface — a Gregorian date on a Persian-locale phone is meaningless.
            .Replace("{ExpiryDate}", PersianText.JalaliDate(expiryDate));

        return SmsTemplatePlaceholders.Apply(rendered, customerName, vehicleType);
    }
}

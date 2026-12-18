using System.Text.Json;
using Aqsat.Application.Bale;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Aqsat.Infrastructure.Bale;

/// <summary>
/// Handles one بله webhook Update for one agency: /start, contact-share linking (owner decision
/// 2026-12-17 — Contact.phone_number comes from Bale's own server, so it is the single factor; no
/// OTP layer), and the «مانده»/«استعلام» balance command for an already-linked customer or
/// marketer. Runs the whole unit of work inside the resolved agency's RLS scope using the same
/// held-open-connection pattern as PortalInvitationService.RunWithAgencyScopeAsync.
/// </summary>
public sealed class BaleWebhookService(
    AppDbContext dbContext, IBaleClient baleClient, ILogger<BaleWebhookService> logger)
{
    private const string WelcomeText =
        "سلام! برای مشاهدهٔ مانده اقساط یا بدهی خود، لطفاً ابتدا با دکمهٔ زیر شمارهٔ تماستان را به اشتراک بگذارید.";
    private const string ContactPromptText = "شمارهٔ تماس من";
    private const string NotFoundText =
        "اطلاعاتی با این شماره یافت نشد یا با چند نفر مطابقت دارد. لطفاً با نمایندگی خود تماس بگیرید.";
    private const string LinkedOkText = "شماره شما با موفقیت تأیید شد. برای مشاهدهٔ مانده، بنویسید «مانده».";
    private const string HelpText = "برای مشاهدهٔ مانده اقساط یا بدهی، بنویسید «مانده».";
    private static readonly string[] BalanceKeywords = ["مانده", "استعلام", "بدهی", "اقساط"];

    public Task HandleUpdateAsync(Guid agencyId, JsonElement update, string? ipAddress, CancellationToken ct) =>
        RunInAgencyScopeAsync(agencyId, async () =>
        {
            if (!update.TryGetProperty("message", out var message))
            {
                return;
            }
            if (!message.TryGetProperty("chat", out var chat) || !chat.TryGetProperty("id", out var chatIdEl))
            {
                return;
            }
            var chatId = chatIdEl.GetInt64();

            if (message.TryGetProperty("contact", out var contact) && contact.TryGetProperty("phone_number", out var phoneEl))
            {
                await HandleContactAsync(agencyId, chatId, phoneEl.GetString(), ipAddress, ct);
                return;
            }

            var text = message.TryGetProperty("text", out var textEl) ? textEl.GetString()?.Trim() : null;
            await HandleTextAsync(agencyId, chatId, text, ct);
        }, ct);

    private async Task HandleTextAsync(Guid agencyId, long chatId, string? text, CancellationToken ct)
    {
        var link = await dbContext.BaleLinks.AsNoTracking()
            .FirstOrDefaultAsync(l => l.ChatId == chatId && l.IsActive && !l.IsDeleted, ct);

        if (text == "/start")
        {
            await baleClient.SendTextAsync(agencyId, chatId, link is null ? WelcomeText : HelpText, ct);
            if (link is null)
            {
                await baleClient.SendContactRequestAsync(agencyId, chatId, ContactPromptText, ct);
            }
            return;
        }

        if (link is null)
        {
            await baleClient.SendTextAsync(agencyId, chatId, WelcomeText, ct);
            await baleClient.SendContactRequestAsync(agencyId, chatId, ContactPromptText, ct);
            return;
        }

        if (text is not null && BalanceKeywords.Any(k => text.Contains(k, StringComparison.Ordinal)))
        {
            var balanceText = link.CustomerId is { } customerId
                ? await BuildCustomerBalanceTextAsync(customerId, ct)
                : await BuildMarketerBalanceTextAsync(link.MarketerId!.Value, ct);
            await baleClient.SendTextAsync(agencyId, chatId, balanceText, ct);
            return;
        }

        await baleClient.SendTextAsync(agencyId, chatId, HelpText, ct);
    }

    private async Task HandleContactAsync(Guid agencyId, long chatId, string? rawPhone, string? ipAddress, CancellationToken ct)
    {
        var last10 = NormalizeLast10(rawPhone);
        if (last10 is null)
        {
            await baleClient.SendTextAsync(agencyId, chatId, NotFoundText, ct);
            return;
        }

        var customers = await dbContext.Customers.AsNoTracking()
            .Where(c => c.Mobile != null && c.Mobile.EndsWith(last10))
            .Select(c => c.Id)
            .ToListAsync(ct);

        if (customers.Count == 1)
        {
            await UpsertLinkAsync(agencyId, chatId, last10, customerId: customers[0], marketerId: null, ipAddress, ct);
            await baleClient.SendTextAsync(agencyId, chatId, LinkedOkText, ct);
            return;
        }

        if (customers.Count == 0)
        {
            var marketers = await dbContext.Marketers.AsNoTracking()
                .Where(m => m.IsActive && m.Mobile.EndsWith(last10))
                .Select(m => m.Id)
                .ToListAsync(ct);

            if (marketers.Count == 1)
            {
                await UpsertLinkAsync(agencyId, chatId, last10, customerId: null, marketerId: marketers[0], ipAddress, ct);
                await baleClient.SendTextAsync(agencyId, chatId, LinkedOkText, ct);
                return;
            }
        }

        // Zero or ambiguous (>1) matches fail identically — never hints at which, so existence is
        // never leaked through the response.
        logger.LogInformation("Bale contact-share link failed for chat {ChatId}: no unique customer/marketer match", chatId);
        await baleClient.SendTextAsync(agencyId, chatId, NotFoundText, ct);
    }

    private async Task UpsertLinkAsync(
        Guid agencyId, long chatId, string mobile, Guid? customerId, Guid? marketerId, string? ipAddress, CancellationToken ct)
    {
        var existing = await dbContext.BaleLinks.FirstOrDefaultAsync(l => l.ChatId == chatId && !l.IsDeleted, ct);
        var now = DateTimeOffset.UtcNow;
        if (existing is not null)
        {
            existing.Mobile = mobile;
            existing.CustomerId = customerId;
            existing.MarketerId = marketerId;
            existing.IsActive = true;
            existing.LinkedAtUtc = now;
            existing.RevokedAtUtc = null;
        }
        else
        {
            existing = new BaleLink
            {
                Id = SequentialGuidGenerator.Next(),
                AgencyId = agencyId,
                ChatId = chatId,
                Mobile = mobile,
                CustomerId = customerId,
                MarketerId = marketerId,
                LinkedAtUtc = now,
                IsActive = true,
            };
            dbContext.BaleLinks.Add(existing);
        }

        dbContext.AuditEntries.Add(new AuditEntry
        {
            AgencyId = agencyId,
            UserId = Guid.Empty,
            UserDisplayName = "بله",
            EntityType = nameof(BaleLink),
            EntityId = existing.Id,
            PolicyId = Guid.Empty,
            Action = AuditAction.BaleLinked,
            Description = customerId is not null
                ? "اتصال چت بله به مشتری از طریق اشتراک مخاطب"
                : "اتصال چت بله به بازاریاب از طریق اشتراک مخاطب",
            OccurredAt = now,
            IpAddress = ipAddress,
        });

        try
        {
            await dbContext.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (SqlExceptionHelper.IsDuplicateKey(ex))
        {
            // A concurrent link attempt for the same (AgencyId, ChatId) — the other request's result
            // stands; this one costs nothing further (same idempotency shape as rule 24).
            dbContext.ChangeTracker.Clear();
        }
    }

    private async Task<string> BuildCustomerBalanceTextAsync(Guid customerId, CancellationToken ct)
    {
        var today = IranClock.Today();
        var installments = await dbContext.Installments.AsNoTracking()
            .Where(i => i.Policy.CustomerId == customerId
                && i.Status != InstallmentStatus.Settled
                && i.Policy.Status != PolicyStatus.Cancelled)
            .OrderBy(i => i.DueDate)
            .Select(i => new { i.Policy.PolicyNumber, i.SeqNo, i.DueDate, Remaining = i.Balance })
            .ToListAsync(ct);

        var receivables = await dbContext.CustomerReceivables.AsNoTracking()
            .Where(r => r.CustomerId == customerId
                && (r.Status == CustomerReceivableStatus.Open || r.Status == CustomerReceivableStatus.PartiallyPaid))
            .Select(r => new { r.Policy.PolicyNumber, Remaining = r.Amount - r.PaidAmount })
            .ToListAsync(ct);

        if (installments.Count == 0 && receivables.Count == 0)
        {
            return "هیچ قسط یا مطالبهٔ بازی برای شما ثبت نشده است.";
        }

        var lines = new List<string> { "مانده اقساط و مطالبات شما:" };
        foreach (var i in installments)
        {
            var overdue = i.DueDate < today ? " (سررسیدگذشته)" : "";
            lines.Add($"بیمهنامهٔ {i.PolicyNumber} — قسط {i.SeqNo}: {i.Remaining:#,0} تومان، سررسید {i.DueDate:yyyy/MM/dd}{overdue}");
        }
        foreach (var r in receivables)
        {
            lines.Add($"مطالبهٔ بیمهنامهٔ {r.PolicyNumber}: {r.Remaining:#,0} تومان");
        }
        var total = installments.Sum(i => i.Remaining) + receivables.Sum(r => r.Remaining);
        lines.Add($"جمع کل بدهی: {total:#,0} تومان");
        return string.Join("\n", lines);
    }

    private async Task<string> BuildMarketerBalanceTextAsync(Guid marketerId, CancellationToken ct)
    {
        var today = IranClock.Today();
        var overdueCount = await dbContext.Installments.AsNoTracking()
            .CountAsync(i => i.Status != InstallmentStatus.Settled
                && i.DueDate < today
                && i.Policy.Status != PolicyStatus.Cancelled
                && i.Policy.MarketerId == marketerId, ct);
        var payable = await dbContext.CommissionEntries.AsNoTracking()
            .Where(c => c.MarketerId == marketerId && c.Status == CommissionStatus.Payable)
            .SumAsync(c => c.Amount, ct);

        return $"کارمزد قابلپرداخت شما: {payable:#,0} تومان\nتعداد اقساط معوق مشتریان شما: {overdueCount}";
    }

    private static string? NormalizeLast10(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return null;
        }
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        return digits.Length >= 10 ? digits[^10..] : null;
    }

    /// <summary>Same connection-holding pattern as PortalInvitationService.RunWithAgencyScopeAsync:
    /// the interceptor stamps session context on connection OPEN, so the connection must stay open
    /// (not reopened per query) for every read/write here to see the same RLS scope.</summary>
    private async Task RunInAgencyScopeAsync(Guid agencyId, Func<Task> work, CancellationToken ct)
    {
        var previousAgency = AgencyContext.Current;
        AgencyContext.Current = agencyId;
        try
        {
            await dbContext.Database.OpenConnectionAsync(ct);
            try
            {
                await work();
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
}

using Aqsat.Domain;
using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Aqsat.Infrastructure.Portal;

/// <summary>Balance snapshot for the header chip — the live balance plus the size of the most recent
/// grant, which the chip uses as the denominator for its low-balance color (owner decision
/// 2026-10-13, change 1). Distinct from the API-contract AgencyCreditBalanceDto so the two layers
/// never collide by name.</summary>
public sealed record AgencyCreditBalanceSnapshot(int Balance, int LastGrantQuantity, bool EverGranted);

/// <summary>
/// One place that reads, grants and consumes an agency's verification credits (owner decision
/// 2026-10-13, change 1). Both the verification chain (consume on a real api.ir inquiry) and the
/// owner/agency controllers (grant, read balance, read history) go through here, so the balance and
/// its ledger can never drift apart.
///
/// Consumption is ATOMIC and safe under concurrency: <see cref="ConsumeForInquiryAsync"/> decrements
/// with a single <c>UPDATE ... SET Balance = Balance - 1 WHERE OrganizationId = @id AND Balance &gt; 0</c>
/// and treats "0 rows affected" as "another request drained the last credit" — it never lets two
/// simultaneous inquiries overdraw the pool, and it never decrements below zero.
/// </summary>
public sealed class AgencyCreditService(AppDbContext dbContext, ILogger<AgencyCreditService> logger)
{
    /// <summary>The one Persian message every zero-balance gate surfaces (rules 15/17): thrown by
    /// the chain start's and the standalone link's pre-flights, and returned by the in-run gate in
    /// <see cref="PolicyVerificationService.RunInquiriesAsync"/> — so an operator always sees the
    /// same clear "buy more credits" reason wherever the gate bites.</summary>
    public const string InsufficientCreditsMessage =
        "اعتبار اعتبارسنجی نمایندگی به پایان رسیده است. برای ادامهٔ اعتبارسنجی، از مالک پلتفرم اعتبار تهیه کنید.";

    /// <summary>Live balance for an agency. No row yet = zero credits (a fresh agency that has never
    /// been granted any).</summary>
    public async Task<int> GetBalanceAsync(Guid organizationId, CancellationToken ct = default) =>
        await dbContext.AgencyCreditBalances.AsNoTracking()
            .Where(b => b.OrganizationId == organizationId)
            .Select(b => (int?)b.Balance)
            .FirstOrDefaultAsync(ct) ?? 0;

    /// <summary>Balance + last-grant quantity for the header chip. LastGrantQuantity is the delta of
    /// the most recent Grant row (the chip's color denominator); 0 and EverGranted=false when the
    /// agency has never been granted credits, so the chip shows a plain locked «۰».</summary>
    public async Task<AgencyCreditBalanceSnapshot> GetBalanceDtoAsync(Guid organizationId, CancellationToken ct = default)
    {
        var balance = await GetBalanceAsync(organizationId, ct);
        var lastGrant = await dbContext.AgencyCreditTransactions.AsNoTracking()
            .Where(t => t.OrganizationId == organizationId && t.Kind == AgencyCreditTransactionKind.Grant)
            .OrderByDescending(t => t.BizId)
            .Select(t => (int?)t.Delta)
            .FirstOrDefaultAsync(ct);
        return new AgencyCreditBalanceSnapshot(balance, lastGrant ?? 0, lastGrant is not null);
    }

    /// <summary>True when the agency has at least one credit — the verification chain checks this
    /// before spending an api.ir call. The authoritative, race-free check is the atomic UPDATE in
    /// <see cref="ConsumeForInquiryAsync"/>; this is the cheap pre-flight that turns "no credits" into
    /// a clear Persian message instead of a failed inquiry.</summary>
    public Task<bool> HasCreditsAsync(Guid organizationId, CancellationToken ct = default) =>
        dbContext.AgencyCreditBalances.AsNoTracking()
            .AnyAsync(b => b.OrganizationId == organizationId && b.Balance > 0, ct);

    /// <summary>
    /// Atomically consumes one credit for a completed real inquiry. Caller must be inside the SAME
    /// DbContext transaction as the CreditReport it just built, so the decrement and the report commit
    /// or roll back together. Returns the new balance on success, or null when the agency had no
    /// credit to spend (another concurrent inquiry drained the last one) — the caller then rolls the
    /// chain back to its pre-inquiry state and surfaces the "buy more credits" message.
    /// </summary>
    public async Task<int?> ConsumeForInquiryAsync(
        Guid organizationId, Guid? policyId, Guid? customerId, string? note, CancellationToken ct = default)
    {
        // The atomic guard: only decrements when a credit is actually there. ExecuteUpdate runs the
        // UPDATE as one statement, so two concurrent inquiries cannot both see Balance=1 and both
        // succeed — the second matches zero rows and is refused here.
        var affected = await dbContext.AgencyCreditBalances
            .Where(b => b.OrganizationId == organizationId && b.Balance > 0)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.Balance, b => b.Balance - 1)
                .SetProperty(b => b.UpdatedAtUtc, DateTimeOffset.UtcNow), ct);
        if (affected == 0)
        {
            logger.LogWarning("Credit consumption refused for agency {AgencyId}: balance already zero.", organizationId);
            return null;
        }

        var newBalance = await dbContext.AgencyCreditBalances.AsNoTracking()
            .Where(b => b.OrganizationId == organizationId)
            .Select(b => b.Balance)
            .FirstAsync(ct);

        dbContext.AgencyCreditTransactions.Add(new AgencyCreditTransaction
        {
            Id = SequentialGuidGenerator.Next(),
            OrganizationId = organizationId,
            Kind = AgencyCreditTransactionKind.Consume,
            Delta = -1,
            BalanceAfter = newBalance,
            Note = note,
            PolicyId = policyId,
            CustomerId = customerId,
            OccurredAtUtc = DateTimeOffset.UtcNow,
        });
        return newBalance;
    }

    /// <summary>
    /// Owner grant: adds <paramref name="quantity"/> credits to an agency, creating its balance row
    /// on first grant, and records the ledger row. Returns the new balance. Caller (a Platform.Owner
    /// controller) is responsible for the SecurityEvent audit row and validation of quantity &gt; 0.
    /// </summary>
    public async Task<int> GrantAsync(
        Guid organizationId, int quantity, Guid grantedByUserId, string? note, CancellationToken ct = default)
    {
        var balance = await dbContext.AgencyCreditBalances.FirstOrDefaultAsync(b => b.OrganizationId == organizationId, ct);
        if (balance is null)
        {
            balance = new AgencyCreditBalance { OrganizationId = organizationId, Balance = 0 };
            dbContext.AgencyCreditBalances.Add(balance);
        }
        balance.Balance += quantity;
        balance.UpdatedAtUtc = DateTimeOffset.UtcNow;

        dbContext.AgencyCreditTransactions.Add(new AgencyCreditTransaction
        {
            Id = SequentialGuidGenerator.Next(),
            OrganizationId = organizationId,
            Kind = AgencyCreditTransactionKind.Grant,
            Delta = quantity,
            BalanceAfter = balance.Balance,
            Note = note,
            GrantedByUserId = grantedByUserId,
            OccurredAtUtc = DateTimeOffset.UtcNow,
        });
        await dbContext.SaveChangesAsync(ct);
        return balance.Balance;
    }

    /// <summary>Balance + the most recent ledger rows (newest first) for the agency's history view.
    /// <paramref name="take"/> is clamped to a sane window so the page can never ask for the whole
    /// ledger. Read by OrganizationId — an agency sees only its own rows.</summary>
    public async Task<(int Balance, IReadOnlyList<AgencyCreditTransaction> Items)> GetHistoryAsync(
        Guid organizationId, int take = 50, CancellationToken ct = default)
    {
        take = take is <= 0 or > 200 ? 50 : take;
        var balance = await GetBalanceAsync(organizationId, ct);
        var items = await dbContext.AgencyCreditTransactions.AsNoTracking()
            .Where(t => t.OrganizationId == organizationId && !t.IsDeleted)
            .OrderByDescending(t => t.BizId)
            .Take(take)
            .ToListAsync(ct);
        return (balance, items);
    }
}

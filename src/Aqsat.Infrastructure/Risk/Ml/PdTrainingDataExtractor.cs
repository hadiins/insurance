using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Infrastructure.Risk.Ml;

/// <summary>
/// Phase 2B — OFFLINE training-data extractor. Turns historical installments/payments into
/// point-in-time (customer, feature-vector, label) rows for <see cref="PdTrainer"/>.
///
/// The single most important correctness property is NO LABEL LEAKAGE: a training row's features
/// describe the customer strictly BEFORE the anchor installment fell due, while its label is that
/// installment's ultimate outcome (default or paid-within-horizon). If features accidentally peeked
/// at the future, the model would look brilliant offline and be useless in production — the exact
/// failure this class is structured to make impossible. <see cref="BuildRow"/> only ever consumes
/// installments with DueDate &lt; anchorDueDate for features; the anchor's payments are used ONLY
/// for its label.
///
/// RLS-safe by construction: it reads only rows visible under the current session context, so the
/// offline trainer sets the context per agency and calls <see cref="BuildAsync"/> once per agency,
/// pooling the rows. The pure <see cref="BuildRow"/> has no DB dependency and is unit-tested directly.
///
/// Documented limitation of this FIRST extractor: returned-cheque history is not reconstructed
/// point-in-time (would require joining cheque status + bounce dates), so ReturnedChequeCount is 0
/// for every row. The default signal is carried by payment-behavior features (on-time rate, overdue
/// depth, current debt), which are the strongest predictors anyway. A later phase can add cheques
/// without changing the feature ORDER.
/// </summary>
public sealed class PdTrainingDataExtractor(AppDbContext dbContext)
{
    /// <summary>One installment as needed for point-in-time feature/label math — the DB row plus its
    /// allocation payments, nothing else, so <see cref="BuildRow"/> stays testable without EF.</summary>
    public sealed record InstallmentSnapshot(
        Guid PolicyId,
        DateOnly DueDate,
        decimal Amount,
        IReadOnlyList<(DateOnly PaidOn, decimal Amount)> Payments,
        DateOnly? SettledOn,
        bool IsDefault);

    /// <summary>Policy-level facts a row needs as of the anchor. IsActive / IsRenewal are the CURRENT
    /// flags — a first offline model accepts this mild simplification (documented); only policies that
    /// already came due before the anchor contribute.</summary>
    public sealed record PolicySnapshot(Guid Id, DateOnly StartDate, bool IsRenewal, bool IsActive);

    /// <summary>
    /// Builds training rows for every customer visible under the current RLS scope. One row per
    /// customer, anchored at the first installment whose outcome is already determined (settled, or
    /// past the default horizon) AND which has at least one earlier installment to derive features
    /// from. Customers without such an anchor are skipped.
    /// </summary>
    public async Task<IReadOnlyList<PdInput>> BuildAsync(
        int horizonDays, DateOnly today, CancellationToken ct = default)
    {
        // Installment has no CustomerId of its own — resolve it through the owning Policy so rows
        // group by customer. RLS still scopes both tables to the current session context.
        var installments = await (
            from i in dbContext.Installments.AsNoTracking()
            join p in dbContext.Policies.AsNoTracking() on i.PolicyId equals p.Id
            select new { i.Id, i.PolicyId, p.CustomerId, i.DueDate, i.Amount })
            .ToListAsync(ct);

        var installmentIds = installments.Select(i => i.Id).ToHashSet();

        var payments = await (
            from a in dbContext.PaymentAllocations.AsNoTracking()
            join p in dbContext.Payments.AsNoTracking() on a.PaymentId equals p.Id
            where installmentIds.Contains(a.InstallmentId)
            select new { a.InstallmentId, p.PaidOn, a.Amount })
            .ToListAsync(ct);

        var policies = await dbContext.Policies.AsNoTracking()
            .Select(p => new { p.Id, p.CustomerId, p.StartDate, p.IsRenewal, p.Status })
            .ToListAsync(ct);

        // Ultimate outcome per installment from FULL history — feeds the label, never the features.
        var paymentsByInstallment = payments
            .GroupBy(x => x.InstallmentId)
            .ToDictionary(g => g.Key, g => g
                .OrderBy(x => x.PaidOn)
                .Select(x => (x.PaidOn, x.Amount))
                .ToList());

        InstallmentSnapshot ToSnapshot(Guid policyId, DateOnly dueDate, decimal amount, Guid id)
        {
            var pays = paymentsByInstallment.TryGetValue(id, out var list)
                ? list
                : new List<(DateOnly, decimal)>();
            var settledOn = ResolveSettledOn(pays, amount);
            var isDefault = !settledOn.HasValue || settledOn.Value.DayNumber - dueDate.DayNumber > horizonDays;
            return new InstallmentSnapshot(policyId, dueDate, amount, pays, settledOn, isDefault);
        }

        var snapshotsByCustomer = installments
            .Select(i => (i.CustomerId, Snap: ToSnapshot(i.PolicyId, i.DueDate, i.Amount, i.Id)))
            .GroupBy(x => x.CustomerId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Snap).OrderBy(s => s.DueDate).ToList());

        var policyById = policies
            .Select(p => new PolicySnapshot(p.Id, p.StartDate, p.IsRenewal, p.Status == PolicyStatus.Active))
            .GroupBy(p => p.Id)
            .ToDictionary(g => g.Key, g => g.First());

        var policiesByCustomer = new Dictionary<Guid, List<PolicySnapshot>>();
        foreach (var inst in installments)
        {
            if (!policyById.TryGetValue(inst.PolicyId, out var ps))
            {
                continue;
            }

            if (!policiesByCustomer.TryGetValue(inst.CustomerId, out var list))
            {
                list = new List<PolicySnapshot>();
                policiesByCustomer[inst.CustomerId] = list;
            }

            if (!list.Any(x => x.Id == ps.Id))
            {
                list.Add(ps);
            }
        }

        var rows = new List<PdInput>();
        foreach (var (customerId, snaps) in snapshotsByCustomer)
        {
            var anchorIndex = snaps.FindIndex(s =>
                IsOutcomeDetermined(s, today, horizonDays)
                && snaps.TakeWhile(x => x.DueDate < s.DueDate).Any());
            if (anchorIndex < 0)
            {
                continue;
            }

            var anchor = snaps[anchorIndex];
            var prior = snaps.Where(s => s.DueDate < anchor.DueDate).ToList();
            var customerPolicies = policiesByCustomer.TryGetValue(customerId, out var ps2)
                ? ps2
                : new List<PolicySnapshot>();

            var row = BuildRow(anchor.DueDate, anchor.IsDefault, prior, customerPolicies, horizonDays);
            if (row is not null)
            {
                rows.Add(row);
            }
        }

        return rows;
    }

    /// <summary>
    /// Pure point-in-time projection. <paramref name="anchorDueDate"/> is the moment we score;
    /// <paramref name="anchorIsDefault"/> is the label. Features come ONLY from
    /// <paramref name="priorInstallments"/> (all with DueDate &lt; anchorDueDate — the caller
    /// guarantees this) and from <paramref name="policies"/> that already came due before the anchor.
    /// Returns null only when there is no prior history at all.
    /// </summary>
    public static PdInput? BuildRow(
        DateOnly anchorDueDate,
        bool anchorIsDefault,
        IReadOnlyList<InstallmentSnapshot> priorInstallments,
        IReadOnlyList<PolicySnapshot> policies,
        int horizonDays)
    {
        if (priorInstallments.Count == 0)
        {
            return null;
        }

        var asOf = anchorDueDate;
        var priorPolicyIds = priorInstallments.Select(i => i.PolicyId).ToHashSet();

        var policyCount = priorPolicyIds.Count;
        var activePolicyCount = policies.Count(p => priorPolicyIds.Contains(p.Id) && p.IsActive);
        var renewalCount = policies.Count(p => priorPolicyIds.Contains(p.Id) && p.IsRenewal);

        var priorStarts = policies.Where(p => priorPolicyIds.Contains(p.Id)).Select(p => p.StartDate).ToList();
        var tenureMonths = priorStarts.Count == 0 ? 0 : MonthsBetween(priorStarts.Min(), asOf);

        decimal currentDebt = 0m;
        decimal overdueAmount = 0m;
        var overdueCount = 0;
        var maxDaysOverdue = 0;
        var hasDefaultHistory = false;
        var settledCount = 0;
        var onTimeSettled = 0;

        foreach (var inst in priorInstallments)
        {
            var paidByAsOf = inst.Payments.Where(p => p.PaidOn <= asOf).Sum(p => p.Amount);
            var settledByAsOf = ResolveSettledOn(
                inst.Payments.Where(p => p.PaidOn <= asOf).ToList(), inst.Amount);

            if (settledByAsOf.HasValue)
            {
                settledCount++;
                if (settledByAsOf.Value <= inst.DueDate)
                {
                    onTimeSettled++;
                }
            }
            else
            {
                var balance = inst.Amount - paidByAsOf;
                if (balance > 0m)
                {
                    currentDebt += balance;
                    overdueAmount += balance;
                    overdueCount++;
                    var days = asOf.DayNumber - inst.DueDate.DayNumber;
                    if (days > maxDaysOverdue)
                    {
                        maxDaysOverdue = days;
                    }

                    if (days > horizonDays)
                    {
                        hasDefaultHistory = true;
                    }
                }
            }
        }

        var features = new RiskFeatures(
            PolicyCount: policyCount,
            ActivePolicyCount: activePolicyCount,
            RenewalCount: renewalCount,
            TenureMonths: tenureMonths,
            CurrentDebtToman: currentDebt,
            OverdueAmountToman: overdueAmount,
            OverdueCount: overdueCount,
            MaxDaysOverdue: maxDaysOverdue,
            HasDefaultHistory: hasDefaultHistory,
            ReturnedChequeCount: 0, // documented first-extractor limitation
            SettledInstallmentCount: settledCount,
            OnTimeSettledCount: onTimeSettled);

        var input = PdFeatureMapper.ToNormalizedInput(features, PdNormalization.Identity);
        input.Label = anchorIsDefault;
        return input;
    }

    private static bool IsOutcomeDetermined(InstallmentSnapshot s, DateOnly today, int horizonDays) =>
        s.SettledOn.HasValue || today.DayNumber - s.DueDate.DayNumber > horizonDays;

    private static DateOnly? ResolveSettledOn(IReadOnlyList<(DateOnly PaidOn, decimal Amount)> orderedPayments, decimal amount)
    {
        decimal cumulative = 0m;
        foreach (var (paidOn, amt) in orderedPayments)
        {
            cumulative += amt;
            if (cumulative >= amount)
            {
                return paidOn;
            }
        }

        return null;
    }

    private static int MonthsBetween(DateOnly from, DateOnly to)
    {
        var months = (to.Year - from.Year) * 12 + (to.Month - from.Month);
        if (to.Day < from.Day)
        {
            months--;
        }

        return months < 0 ? 0 : months;
    }
}

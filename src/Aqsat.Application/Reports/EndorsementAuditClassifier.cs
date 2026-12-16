namespace Aqsat.Application.Reports;

/// <summary>
/// The classification behind «گزارش الحاقیه‌های نقدی». Kept out of the controller as a pure
/// function so the rules are testable without a database, and so the report and any future
/// settlement screen answer the same question the same way.
///
/// Flags are codes, not Persian labels — statuses elsewhere in the system follow the same rule
/// (Persian lives in the frontend), so exports and tests never depend on a translated string.
/// </summary>
public static class EndorsementAuditClassifier
{
    /// <summary>The policy owes money because an endorsement raised the total after payment.</summary>
    public const string Debtor = "debtor";

    /// <summary>The customer paid more than the policy now totals — that money is a credit owed
    /// back, never a hidden zero under «تسویه شده».</summary>
    public const string CustomerCredit = "customer_credit";

    /// <summary>Commission recorded in the ledger is less than the commission the current premium
    /// deserves (the endorsement raised the base and nothing re-derived the slice).</summary>
    public const string CommissionGap = "commission_gap";

    /// <summary>At least one endorsement predates CollectibleAmount, so its receivable cannot be
    /// computed from stored data. Deliberately reported instead of inferred.</summary>
    public const string CollectibleMissing = "collectible_missing";

    public static IReadOnlyList<string> Flags(
        decimal outstanding, decimal expectedCommission, decimal recordedCommission, int missingCollectibleCount)
    {
        var flags = new List<string>(4);

        if (outstanding > 0m)
        {
            flags.Add(Debtor);
        }
        else if (outstanding < 0m)
        {
            flags.Add(CustomerCredit);
        }

        // Whole tomans everywhere else in the system: any positive gap is money the marketer/agency
        // is owed and was never recorded, so it is never rounded away.
        if (expectedCommission - recordedCommission > 0m)
        {
            flags.Add(CommissionGap);
        }

        if (missingCollectibleCount > 0)
        {
            flags.Add(CollectibleMissing);
        }

        return flags;
    }
}

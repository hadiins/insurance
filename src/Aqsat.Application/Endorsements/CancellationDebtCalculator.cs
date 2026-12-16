namespace Aqsat.Application.Endorsements;

/// <summary>
/// بدهی مشتری هنگام ابطال بیمه‌نامه — the premium share for the coverage period that already
/// elapsed (what the insurer keeps and the agency has paid) minus the money actually collected
/// from the customer, never below zero. Uses the exact same elapsed-month arithmetic as the
/// cancellation refund suggestion, so both numbers agree on the elapsed share.
/// </summary>
public static class CancellationDebtCalculator
{
    /// <summary>بدهی از سهم حق‌بیمهٔ سپری‌شده و پول وصول‌شده — for callers that already ran
    /// <see cref="CancellationRefundCalculator.Suggest"/> and must not compute the elapsed share twice.</summary>
    public static decimal Debt(decimal elapsedPremium, decimal collected) =>
        Math.Max(0m, elapsedPremium - Math.Max(0m, collected));

    public static decimal Debt(
        decimal totalReceivable, decimal collected, DateOnly coverageStart, DateOnly coverageEnd, DateOnly cancelDate)
    {
        var (_, _, _, elapsedPremium) = CancellationRefundCalculator.Suggest(
            totalReceivable, 0m, coverageStart, coverageEnd, cancelDate);
        return Debt(elapsedPremium, collected);
    }
}

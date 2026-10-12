namespace Aqsat.Infrastructure.Risk.Ml;

/// <summary>
/// Phase 2B — the SINGLE mapping from <see cref="RiskFeatures"/> to the model's feature vector. Both
/// offline training and in-app inference call <see cref="ToNormalizedInput"/> (never rebuild the
/// vector by hand), so a feature can never silently drift between the two — the whole reason the
/// order/meaning lives in <see cref="PdModel"/> and the mapping lives here in exactly one place.
///
/// Pure function of its inputs (no DB, no clock, no DI): the same <see cref="RiskFeatures"/> always
/// yields the same vector, which is what makes the mapper directly unit-testable and what makes
/// offline training and online scoring provably consistent.
/// </summary>
public static class PdFeatureMapper
{
    /// <summary>
    /// Stand-in for <see cref="RiskFeatures.OnTimeRatePercent"/> when it is null (a customer with no
    /// settled installment yet — the ratio over zero samples). 50 is deliberately NEUTRAL on the
    /// 0..100 scale: not optimistic (100, "assume good") nor pessimistic (0, "assume bad"). It only
    /// ever affects the on-time column; the customer's risk is otherwise carried by the zero-valued
    /// history columns and, upstream, by <see cref="RiskFeatures.HasAnyEvidence"/> which the rule
    /// engine already treats as an insufficient-data state. Using a shared constant (vs. dropping the
    /// column) keeps the vector a fixed length and, crucially, is applied identically at training and
    /// inference so the model never sees a different imputation than it was trained on.
    /// </summary>
    private const float MissingOnTimeRatePercent = 50f;

    /// <summary>
    /// Projects <paramref name="features"/> onto the fixed vector declared in <see cref="PdModel"/>,
    /// in RAW (un-normalized) units, in the documented index order. Monetary decimals (whole Toman)
    /// are cast to float — the subsequent mean/std normalization in
    /// <see cref="PdNormalization.Normalize"/> puts every column on a comparable scale, so the wider
    /// float range is never a precision concern here.
    /// </summary>
    public static float[] ToRawVector(RiskFeatures features) =>
        new[]
        {
            (float)features.PolicyCount,          // PdModel.F_PolicyCount
            (float)features.ActivePolicyCount,    // PdModel.F_ActivePolicyCount
            (float)features.RenewalCount,         // PdModel.F_RenewalCount
            (float)features.TenureMonths,         // PdModel.F_TenureMonths
            (float)features.CurrentDebtToman,     // PdModel.F_CurrentDebtToman
            (float)features.OverdueAmountToman,   // PdModel.F_OverdueAmountToman
            (float)features.OverdueCount,         // PdModel.F_OverdueCount
            (float)features.MaxDaysOverdue,       // PdModel.F_MaxDaysOverdue
            features.HasDefaultHistory ? 1f : 0f, // PdModel.F_HasDefaultHistory
            (float)features.ReturnedChequeCount,  // PdModel.F_ReturnedChequeCount
            features.OnTimeRatePercent is { } rate // PdModel.F_OnTimeRatePercent
                ? (float)rate
                : MissingOnTimeRatePercent
        };

    /// <summary>
    /// Raw vector then standardized by <paramref name="normalization"/>, wrapped as a
    /// <see cref="PdInput"/> ready for both <c>PredictionEngine</c> scoring and (with
    /// <see cref="PdInput.Label"/> set) offline training. Pass <see cref="PdNormalization.Identity"/>
    /// to skip normalization.
    /// </summary>
    public static PdInput ToNormalizedInput(RiskFeatures features, PdNormalization normalization) =>
        new() { Features = normalization.Normalize(ToRawVector(features)) };
}

using Microsoft.ML.Data;

namespace Aqsat.Infrastructure.Risk.Ml;

/// <summary>
/// Phase 2B — Probability-of-Default (PD) layer that sits BESIDE the rule engine, never replacing
/// it (docs Phase 2A §33 / CLAUDE.md: "AI/ML never replaces the rule engine"). The rule engine
/// still decides; PD is advisory only.
///
/// This file is the single source of truth for the model's feature contract — the exact order and
/// the shared normalization are consumed identically by OFFLINE training and by in-app INFERENCE,
/// so a feature can never silently drift between the two. Everything here is pure data + mapping
/// with no database or DI dependency, which keeps it trivially unit-testable.
///
/// Model: SdcaLogisticRegression — chosen because it emits a CALIBRATED probability (a real
/// requirement for PD, unlike a raw margin), it is light enough for shared hosting, and it needs no
/// native/Python runtime. Training is offline; the app only loads the serialized model and scores.
/// </summary>
public static class PdModel
{
    /// <summary>Bumped whenever the feature vector or label definition changes, so a stale deployed
    /// model file is never silently used against features it was not trained on. Stored on every
    /// <c>RiskAssessment</c> row via <see cref="Aqsat.Domain.RiskAssessment.ModelVersion"/>.</summary>
    public const string CurrentModelVersion = "pd-sdca-1.0";

    /// <summary>Number of input features. Fixed and asserted against the vector length at both
    /// training and inference time.</summary>
    public const int FeatureCount = 11;

    // ---- Fixed, documented feature order (index == array position) -------------------------------
    // Monetary features are in whole Toman; they are mean/std normalized by <see cref="PdNormalization"/>
    // before reaching the linear model so no single large-magnitude column dominates convergence.
    public const int F_PolicyCount = 0;
    public const int F_ActivePolicyCount = 1;
    public const int F_RenewalCount = 2;
    public const int F_TenureMonths = 3;
    public const int F_CurrentDebtToman = 4;
    public const int F_OverdueAmountToman = 5;
    public const int F_OverdueCount = 6;
    public const int F_MaxDaysOverdue = 7;
    public const int F_HasDefaultHistory = 8;
    public const int F_ReturnedChequeCount = 9;
    public const int F_OnTimeRatePercent = 10;
}

/// <summary>One training/inference row. <see cref="Label"/> is only populated for training rows
/// (true = the customer defaulted within the horizon); inference rows leave it false and read
/// <see cref="PdPrediction.Probability"/> instead.</summary>
public sealed class PdInput
{
    public bool Label { get; set; }

    [VectorType(PdModel.FeatureCount)]
    public float[] Features { get; set; } = new float[PdModel.FeatureCount];
}

/// <summary>Output of a PD score. <see cref="Probability"/> is the calibrated P(default) in [0,1].</summary>
public sealed class PdPrediction
{
    public bool PredictedLabel { get; set; }
    public float Score { get; set; }
    public float Probability { get; set; }
}

/// <summary>
/// Per-feature mean / standard-deviation learned during offline training and persisted with the
/// model so inference applies the EXACT same standardization. A null/identity instance normalizes
/// nothing (safe fallback when a model is loaded without stats — the PD simply becomes advisory-raw
/// and the rule engine is unaffected). StdDev is floored to avoid divide-by-zero on a constant
/// column (e.g. a tenant where every customer has zero returned cheques).
/// </summary>
public sealed record PdNormalization(float[] Mean, float[] StdDev)
{
    public static PdNormalization Identity { get; } =
        new(new float[PdModel.FeatureCount], Enumerable.Repeat(1f, PdModel.FeatureCount).ToArray());

    public float[] Normalize(float[] raw)
    {
        if (raw.Length != PdModel.FeatureCount)
        {
            throw new ArgumentException(
                $"Expected {PdModel.FeatureCount} features but got {raw.Length}.", nameof(raw));
        }

        var result = new float[PdModel.FeatureCount];
        for (var i = 0; i < PdModel.FeatureCount; i++)
        {
            var sd = StdDev[i] < 1e-6f ? 1f : StdDev[i];
            result[i] = (raw[i] - Mean[i]) / sd;
        }

        return result;
    }
}

/// <summary>
/// Deployment sidecar: the normalization stats PLUS the model version they were trained with,
/// serialized to a small JSON file dropped next to the ML.NET model. Kept separate from
/// <see cref="PdNormalization"/> so the pure math type stays version-agnostic — training computes
/// stats without knowing the deploy filename, and the inference service reads this, applies the
/// stats, and stamps the version onto every <c>RiskAssessment</c> it scores. This is what lets a
/// stale deployed model file be detected rather than silently scoring against the wrong features.
/// </summary>
public sealed record PdSidecar(string ModelVersion, float[] Mean, float[] StdDev)
{
    public PdNormalization ToNormalization() => new(Mean, StdDev);
}

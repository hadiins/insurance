using Aqsat.Infrastructure.Risk;
using Aqsat.Infrastructure.Risk.Ml;
using Xunit;

namespace Aqsat.UnitTests.Risk;

/// <summary>
/// Phase 2B — the extractor's NO-LABEL-LEAKAGE guarantee is the whole point of the ML layer, so it
/// is tested directly on the pure <see cref="PdTrainingDataExtractor.BuildRow"/> with plain lists
/// (no DB). Features describe the customer strictly BEFORE the anchor due date; the anchor's own
/// outcome is only ever the label.
///
/// Note: <see cref="BuildRow"/> normalizes with <see cref="PdNormalization.Identity"/> (mean 0,
/// std 1), which is an exact no-op — so the emitted vector equals the RAW feature values and each
/// column can be asserted by its documented <see cref="PdModel"/> index.
/// </summary>
public class PdTrainingDataExtractorTests
{
    private static PdTrainingDataExtractor.InstallmentSnapshot Inst(
        DateOnly due, decimal amount, Guid? policyId, params (DateOnly PaidOn, decimal Amount)[] payments) =>
        new(policyId ?? Guid.NewGuid(), due, amount, payments, SettledOn: null, IsDefault: false);

    private static PdTrainingDataExtractor.PolicySnapshot Pol(Guid id, DateOnly start, bool renewal = false, bool active = true) =>
        new(id, start, renewal, active);

    [Fact]
    public void BuildRow_ignores_the_anchor_outcome_in_features_only_label_carries_it()
    {
        // One prior installment paid on time before the anchor; the anchor itself is unpaid (default).
        var prior = new[] { Inst(new DateOnly(2025, 1, 1), 1_000m, null, (new DateOnly(2025, 1, 1), 1_000m)) };
        var row = PdTrainingDataExtractor.BuildRow(
            anchorDueDate: new DateOnly(2025, 2, 1), anchorIsDefault: true, prior, Array.Empty<PdTrainingDataExtractor.PolicySnapshot>(), horizonDays: 30);

        Assert.NotNull(row);
        Assert.True(row!.Label, "anchor default must be the label");
        // Features come ONLY from the prior (on-time) installment — the anchor's non-payment is invisible here.
        Assert.Equal(100f, row.Features[PdModel.F_OnTimeRatePercent]); // 1 settled, 1 on time
        Assert.Equal(0f, row.Features[PdModel.F_OverdueCount]);
        Assert.Equal(0f, row.Features[PdModel.F_CurrentDebtToman]);
    }

    [Fact]
    public void BuildRow_reconstructs_overdue_depth_and_default_history_as_of_the_anchor()
    {
        // Prior installment due 2025-01-01, never paid; anchor is 59 days later (> 30-day horizon).
        var prior = new[] { Inst(new DateOnly(2025, 1, 1), 5_000m, null) };
        var row = PdTrainingDataExtractor.BuildRow(
            anchorDueDate: new DateOnly(2025, 3, 1), anchorIsDefault: true, prior, Array.Empty<PdTrainingDataExtractor.PolicySnapshot>(), horizonDays: 30);

        Assert.NotNull(row);
        Assert.Equal(1f, row.Features[PdModel.F_OverdueCount]);
        Assert.Equal(59f, row.Features[PdModel.F_MaxDaysOverdue]);
        Assert.Equal(5_000f, row.Features[PdModel.F_CurrentDebtToman]);
        Assert.Equal(5_000f, row.Features[PdModel.F_OverdueAmountToman]);
        Assert.Equal(1f, row.Features[PdModel.F_HasDefaultHistory]); // 59 > 30
        Assert.Equal(50f, row.Features[PdModel.F_OnTimeRatePercent]); // no settled history → neutral imputation
    }

    [Fact]
    public void BuildRow_counts_policies_and_tenure_from_prior_history_only()
    {
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var prior = new[]
        {
            Inst(new DateOnly(2025, 1, 1), 1_000m, p1, (new DateOnly(2025, 1, 5), 1_000m)),
            Inst(new DateOnly(2025, 2, 1), 1_000m, p2, (new DateOnly(2025, 2, 5), 1_000m)),
        };
        var policies = new[]
        {
            Pol(p1, new DateOnly(2024, 7, 1), renewal: false, active: true),
            Pol(p2, new DateOnly(2025, 1, 1), renewal: true, active: false),
        };
        var row = PdTrainingDataExtractor.BuildRow(
            anchorDueDate: new DateOnly(2025, 3, 1), anchorIsDefault: false, prior, policies, horizonDays: 30);

        Assert.NotNull(row);
        Assert.Equal(2f, row.Features[PdModel.F_PolicyCount]);
        Assert.Equal(1f, row.Features[PdModel.F_ActivePolicyCount]); // only p1 active
        Assert.Equal(1f, row.Features[PdModel.F_RenewalCount]);      // only p2 renewal
        Assert.Equal(8f, row.Features[PdModel.F_TenureMonths]);      // 2024-07-01 -> 2025-03-01
        Assert.False(row!.Label);
    }

    [Fact]
    public void BuildRow_returns_null_without_prior_history()
    {
        var row = PdTrainingDataExtractor.BuildRow(
            anchorDueDate: new DateOnly(2025, 2, 1), anchorIsDefault: true,
            Array.Empty<PdTrainingDataExtractor.InstallmentSnapshot>(),
            Array.Empty<PdTrainingDataExtractor.PolicySnapshot>(), horizonDays: 30);

        Assert.Null(row);
    }

    [Fact]
    public void BuildRow_emits_the_declared_feature_vector_length()
    {
        var prior = new[] { Inst(new DateOnly(2025, 1, 1), 1_000m, null, (new DateOnly(2025, 1, 1), 1_000m)) };
        var row = PdTrainingDataExtractor.BuildRow(
            new DateOnly(2025, 2, 1), true, prior, Array.Empty<PdTrainingDataExtractor.PolicySnapshot>(), 30);

        Assert.NotNull(row);
        Assert.Equal(PdModel.FeatureCount, row!.Features.Length);
    }
}

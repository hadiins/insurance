using Aqsat.Infrastructure.Risk;
using Aqsat.Infrastructure.Risk.Ml;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Aqsat.UnitTests.Risk;

/// <summary>
/// Phase 2B — proves the whole OFFLINE→DEPLOY→INFER loop on synthetic, linearly-separable data:
/// train, persist the model + sidecar, reload through <see cref="PdInferenceService"/>, and confirm a
/// clearly-good customer scores a LOW calibrated PD while a clearly-bad one scores HIGH. Also asserts
/// the fail-soft contract: a missing model leaves the service in rule-engine-only mode (Predict → null).
/// </summary>
public class PdTrainerTests
{
    private static PdInput Raw(RiskFeatures features, bool label)
    {
        var input = new PdInput { Label = label, Features = PdFeatureMapper.ToRawVector(features) };
        return input;
    }

    private static RiskFeatures Good() => new(
        PolicyCount: 3, ActivePolicyCount: 3, RenewalCount: 0, TenureMonths: 24,
        CurrentDebtToman: 0m, OverdueAmountToman: 0m, OverdueCount: 0, MaxDaysOverdue: 0,
        HasDefaultHistory: false, ReturnedChequeCount: 0, SettledInstallmentCount: 10, OnTimeSettledCount: 10);

    private static RiskFeatures Bad() => new(
        PolicyCount: 1, ActivePolicyCount: 1, RenewalCount: 0, TenureMonths: 6,
        CurrentDebtToman: 5_000_000m, OverdueAmountToman: 5_000_000m, OverdueCount: 3, MaxDaysOverdue: 90,
        HasDefaultHistory: true, ReturnedChequeCount: 0, SettledInstallmentCount: 2, OnTimeSettledCount: 0);

    [Fact]
    public void Train_then_infer_separates_good_from_bad_and_is_calibrated()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pd-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var rows = new List<PdInput>();
            for (var i = 0; i < 40; i++)
            {
                rows.Add(Raw(Good(), label: false));
                rows.Add(Raw(Bad(), label: true));
            }

            var result = PdTrainer.Train(rows, dir);

            Assert.Equal(80, result.RowCount);
            Assert.Equal(40, result.PositiveCount);
            Assert.True(File.Exists(result.ModelPath));
            Assert.True(File.Exists(result.SidecarPath));
            // Perfectly separable synthetic data — the linear model must be strongly discriminative.
            Assert.True(result.AreaUnderRocCurve > 0.9, $"AUC too low: {result.AreaUnderRocCurve}");
            Assert.True(result.Accuracy > 0.8, $"accuracy too low: {result.Accuracy}");
            Assert.Equal(PdModel.CurrentModelVersion, result.ModelVersion);

            var inference = new PdInferenceService(
                NullLogger<PdInferenceService>.Instance, result.ModelPath, result.SidecarPath);
            inference.Load();
            Assert.True(inference.IsModelLoaded);

            var goodPd = inference.Predict(Good());
            var badPd = inference.Predict(Bad());
            Assert.NotNull(goodPd);
            Assert.NotNull(badPd);
            Assert.True(goodPd!.ProbabilityOfDefault < 0.3m, $"good PD too high: {goodPd.ProbabilityOfDefault}");
            Assert.True(badPd!.ProbabilityOfDefault > 0.7m, $"bad PD too low: {badPd.ProbabilityOfDefault}");
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void Missing_model_is_fail_soft_rule_engine_only()
    {
        var missing = Path.Combine(Path.GetTempPath(), "pd-absent-" + Guid.NewGuid().ToString("N"), "pd-model.zip");
        var inference = new PdInferenceService(
            NullLogger<PdInferenceService>.Instance, missing, missing + ".sidecar.json");

        inference.Load();

        Assert.False(inference.IsModelLoaded);
        Assert.Null(inference.Predict(Good()));
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
            // best-effort temp cleanup
        }
    }
}

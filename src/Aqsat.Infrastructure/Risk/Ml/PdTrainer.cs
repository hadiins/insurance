using System.Text.Json;
using Microsoft.ML;
using Microsoft.ML.Data;

namespace Aqsat.Infrastructure.Risk.Ml;

/// <summary>
/// OFFLINE trainer for the Phase-2B PD model (see <see cref="PdModel"/>). Runs on a dev machine
/// against a historical extract — NEVER inside the app on shared hosting. It:
///   1. learns per-feature mean/std from the raw rows and standardizes them,
///   2. trains a calibrated <c>SdcaLogisticRegression</c> binary classifier,
///   3. evaluates it (AUC / log-loss) on the same data (a held-out split is the caller's concern),
///   4. serializes the ML.NET model AND a JSON <see cref="PdSidecar"/> (version + stats) so the app's
///      <c>PdInferenceService</c> reproduces the identical standardization at scoring time.
///
/// The rule engine is untouched: PD is advisory, and a missing/broken model degrades to "no PD"
/// rather than failing issuance. See docs Phase 2A §33 and CLAUDE.md ("AI/ML never replaces the
/// rule engine").
/// </summary>
public static class PdTrainer
{
    /// <summary>Immutable result of a training run: where the artifacts landed and how well the
    /// model fit. Returned so the caller can log/assert on quality before deploying the model.</summary>
    public sealed record TrainResult(
        string ModelPath,
        string SidecarPath,
        int RowCount,
        int PositiveCount,
        double Accuracy,
        double AreaUnderRocCurve,
        double LogLoss,
        string ModelVersion);

    /// <summary>
    /// Trains and persists a PD model.
    /// </summary>
    /// <param name="rawRows">Training rows with RAW (un-normalized) feature vectors and labels.</param>
    /// <param name="outputDirectory">Where <c>pd-model.zip</c> and <c>pd-model.sidecar.json</c> are written.</param>
    /// <param name="modelVersion">Version stamped into the sidecar; defaults to
    /// <see cref="PdModel.CurrentModelVersion"/>.</param>
    public static TrainResult Train(IReadOnlyList<PdInput> rawRows, string outputDirectory, string? modelVersion = null)
    {
        if (rawRows is null || rawRows.Count == 0)
        {
            throw new ArgumentException("Training requires at least one row.", nameof(rawRows));
        }

        var version = modelVersion ?? PdModel.CurrentModelVersion;
        var featureCount = PdModel.FeatureCount;

        foreach (var row in rawRows)
        {
            if (row.Features.Length != featureCount)
            {
                throw new ArgumentException(
                    $"Every training row must have exactly {featureCount} features; got {row.Features.Length}.");
            }
        }

        // ---- 1. Learn per-feature mean/std from the raw data, then standardize in memory. -------
        // Computed here (not inside the ML.NET pipeline) so the identical stats are persisted to the
        // sidecar and reused verbatim by inference — the single source of truth is PdNormalization.
        var mean = new double[featureCount];
        foreach (var row in rawRows)
        {
            for (var i = 0; i < featureCount; i++)
            {
                mean[i] += row.Features[i];
            }
        }
        for (var i = 0; i < featureCount; i++)
        {
            mean[i] /= rawRows.Count;
        }

        var variance = new double[featureCount];
        foreach (var row in rawRows)
        {
            for (var i = 0; i < featureCount; i++)
            {
                var d = row.Features[i] - mean[i];
                variance[i] += d * d;
            }
        }
        var std = new float[featureCount];
        for (var i = 0; i < featureCount; i++)
        {
            // Population std; floored the same way PdNormalization floors at inference time.
            std[i] = (float)Math.Sqrt(variance[i] / rawRows.Count);
        }

        var normalization = new PdNormalization(
            Array.ConvertAll(mean, m => (float)m), std);

        var normalized = rawRows
            .Select(r => new PdInput { Label = r.Label, Features = normalization.Normalize(r.Features) })
            .ToList();

        // ---- 2. Train the calibrated linear model. ---------------------------------------------
        var mlContext = new MLContext(seed: 42);
        var dataView = mlContext.Data.LoadFromEnumerable(normalized);

        var options = new Microsoft.ML.Trainers.SdcaLogisticRegressionBinaryTrainer.Options
        {
            LabelColumnName = nameof(PdInput.Label),
            FeatureColumnName = nameof(PdInput.Features),
        };

        var pipeline = mlContext.BinaryClassification.Trainers
            .SdcaLogisticRegression(options)
            .Fit(dataView);

        // ---- 3. Evaluate fit quality (AUC / log-loss) for the caller to gate deployment. -------
        var predictions = pipeline.Transform(dataView);
        var metrics = mlContext.BinaryClassification.Evaluate(
            predictions, labelColumnName: nameof(PdInput.Label));

        // ---- 4. Persist the ML.NET model + a JSON sidecar carrying version and stats. ----------
        Directory.CreateDirectory(outputDirectory);
        var modelPath = Path.Combine(outputDirectory, "pd-model.zip");
        var sidecarPath = Path.Combine(outputDirectory, "pd-model.sidecar.json");

        using (var fs = File.Create(modelPath))
        {
            mlContext.Model.Save(pipeline, dataView.Schema, fs);
        }

        var sidecar = new PdSidecar(
            version,
            Array.ConvertAll(mean, m => (float)m),
            std);
        File.WriteAllText(sidecarPath, JsonSerializer.Serialize(sidecar, new JsonSerializerOptions
        {
            WriteIndented = true,
        }));

        return new TrainResult(
            modelPath,
            sidecarPath,
            rawRows.Count,
            normalized.Count(r => r.Label),
            metrics.Accuracy,
            metrics.AreaUnderRocCurve,
            metrics.LogLoss,
            version);
    }
}

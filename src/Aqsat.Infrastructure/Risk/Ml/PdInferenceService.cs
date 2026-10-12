using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.ML;

namespace Aqsat.Infrastructure.Risk.Ml;

/// <summary>
/// Runtime inference service for the Phase 2B "Probability of Default" (PD) model.
///
/// This is the single injection point where PD enters the risk pipeline. It loads a
/// pre-trained model produced offline by <see cref="PdTrainer"/> and exposes calibrated
/// probabilities. It NEVER feeds back into training data — a live prediction must not leak
/// into future training labels.
///
/// Fail-soft by design (CLAUDE.md: the rule engine is the source of truth):
/// if the model file is missing or corrupt at startup, <see cref="IsModelLoaded"/> is
/// false and <see cref="Predict"/> returns null — the caller treats it exactly as if
/// ML had never been deployed, and the rule engine decides alone. This matches the
/// documented behavior that the whole Phase 2A chain is opt-in, and a missing model
/// must never break issuance.
///
/// The model + normalization stats are stored as a sidecar JSON file (see
/// <see cref="PdSidecar"/>) so the deployment story is trivial: drop the two files next to
/// the app, restart, done. No re-training, no database column, no config surface.
/// </summary>
public sealed class PdInferenceService
{
    private readonly ILogger<PdInferenceService> _logger;
    private readonly string _modelPath;
    private readonly string _normalizationPath;

    private PredictionEngine<PdInput, PdPrediction>? _engine;
    private PdNormalization _normalization = PdNormalization.Identity;
    private string _modelVersion = PdModel.CurrentModelVersion;
    private bool _loadAttempted;

    public PdInferenceService(ILogger<PdInferenceService> logger, string modelPath, string normalizationPath)
    {
        _logger = logger;
        _modelPath = modelPath;
        _normalizationPath = normalizationPath;
    }

    /// <summary>True once a valid model + normalization sidecar have been loaded at startup.</summary>
    public bool IsModelLoaded => _engine is not null;

    /// <summary>Loads the model and normalization sidecar. Safe to call once at startup;
    /// never throws — on any failure <see cref="IsModelLoaded"/> stays false.</summary>
    public void Load()
    {
        _loadAttempted = true;
        try
        {
            if (!File.Exists(_modelPath) || !File.Exists(_normalizationPath))
            {
                _logger.LogInformation(
                    "PD model not present at {ModelPath}; running in rule-engine-only mode.",
                    _modelPath);
                return;
            }

            var sidecar = JsonSerializer.Deserialize<PdSidecar>(File.ReadAllText(_normalizationPath));
            if (sidecar is null
                || sidecar.Mean.Length != PdModel.FeatureCount
                || sidecar.StdDev.Length != PdModel.FeatureCount)
            {
                _logger.LogWarning(
                    "PD normalization sidecar at {Path} is missing or malformed; running in rule-engine-only mode.",
                    _normalizationPath);
                return;
            }

            _normalization = sidecar.ToNormalization();
            _modelVersion = string.IsNullOrWhiteSpace(sidecar.ModelVersion)
                ? PdModel.CurrentModelVersion
                : sidecar.ModelVersion;

            var mlContext = new MLContext(seed: 0);
            var model = mlContext.Model.Load(_modelPath, out _);
            _engine = mlContext.Model.CreatePredictionEngine<PdInput, PdPrediction>(model);
            _logger.LogInformation(
                "PD model loaded from {ModelPath} (modelVersion={Version}).",
                _modelPath, _modelVersion);
        }
        catch (Exception ex)
        {
            // Fail-soft: a broken model file must not take the app down at startup.
            _logger.LogWarning(ex, "Failed to load PD model; running in rule-engine-only mode.");
            _engine = null;
        }
    }

    /// <summary>
    /// Predicts the calibrated probability of default for one customer, given their
    /// current risk features. Returns null when no model is loaded (fail-soft) so the
    /// caller can skip PD entirely and let the rule engine decide.
    /// </summary>
    public PdResult? Predict(RiskFeatures features)
    {
        // Lazy self-load: the first assessment triggers a one-time model load, so DI can register
        // this as a plain singleton with no startup hook and the rule engine keeps working when no
        // model file is deployed. Idempotent — Load() is a no-op once attempted and successful.
        if (_engine is null && !_loadAttempted)
        {
            Load();
        }

        if (_engine is null)
        {
            return null;
        }

        var input = PdFeatureMapper.ToNormalizedInput(features, _normalization);
        var output = _engine.Predict(input);

        // Clamp the calibrated probability to [0,1] — logistic output is already bounded
        // by the sigmoid, but defensive clamping protects against numerical edge cases.
        var pd = Math.Clamp(output.Probability, 0f, 1f);

        return new PdResult((decimal)pd, _modelVersion);
    }
}

/// <summary>Result of a PD prediction: the calibrated probability and the model version
/// that produced it, so the dashboard can always label which model is live.</summary>
public sealed record PdResult(decimal ProbabilityOfDefault, string ModelVersion);

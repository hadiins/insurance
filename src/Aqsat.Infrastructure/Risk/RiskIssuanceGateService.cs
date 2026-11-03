using Aqsat.Domain;
using Aqsat.Domain.Enums;
using Aqsat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Infrastructure.Risk;

/// <summary>
/// Wires the persisted <see cref="IssuanceGateMode"/> + latest <see cref="RiskAssessment.Decision"/>
/// into the issuance/payment gating flow. Purely a read-side gate — it never mutates state.
///
/// Mode semantics (owner decision 2026-09-03):
///   Informational — display only, never blocks
///   SoftBlock     — DECLINE blocks issuance unless the agent clears it via risk review first
///   HardBlock     — DECLINE refuses issuance outright
///
/// A customer with no assessment on file is never blocked (nothing to decide on).
/// </summary>
public sealed class RiskIssuanceGateService
{
    private readonly AppDbContext _db;
    private readonly RiskAssessmentService _riskService;

    public RiskIssuanceGateService(AppDbContext db, RiskAssessmentService riskService)
    {
        _db = db;
        _riskService = riskService;
    }

    /// <summary>Evaluates whether the given customer's risk decision blocks issuance.</summary>
    public async Task<IssuanceGateResult> EvaluateAsync(
        Guid customerId, Guid organizationId, CancellationToken ct = default)
    {
        var settings = await _riskService.GetSettingsAsync(organizationId, ct);

        var latest = await _db.RiskAssessments.AsNoTracking()
            .Where(a => a.CustomerId == customerId)
            .OrderByDescending(a => a.CalculatedAt)
            .FirstOrDefaultAsync(ct);

        if (latest is null)
        {
            return new IssuanceGateResult(
                settings.IssuanceGateMode, null, false, false, false, string.Empty);
        }

        var isHardBlock = settings.IssuanceGateMode == IssuanceGateMode.HardBlock
            && latest.Decision == RiskDecision.Decline;

        var isSoftBlock = settings.IssuanceGateMode == IssuanceGateMode.SoftBlock
            && latest.Decision == RiskDecision.Decline;

        var isBlocked = isHardBlock || isSoftBlock;

        var reason = isBlocked
            ? $"ایجاد بیمه‌نامه برای این مشتری به دلیل تصمیم «رد» ریسک مسدود است (حالت: {GateModeFa(settings.IssuanceGateMode)})."
            : string.Empty;

        return new IssuanceGateResult(
            settings.IssuanceGateMode,
            latest.Decision,
            HasAssessment: true,
            IsBlocked: isBlocked,
            IsSoftBlockOverrideAvailable: isSoftBlock,
            Reason: reason);
    }

    private static string GateModeFa(IssuanceGateMode mode) => mode switch
    {
        IssuanceGateMode.Informational => "اطلاع‌رسانی",
        IssuanceGateMode.SoftBlock => "مسدودسازی نرم (قابل رفع توسط بررسی دستی)",
        IssuanceGateMode.HardBlock => "مسدودسازی سخت",
        _ => mode.ToString(),
    };
}

public sealed record IssuanceGateResult(
    IssuanceGateMode Mode,
    RiskDecision? Decision,
    bool HasAssessment,
    bool IsBlocked,
    bool IsSoftBlockOverrideAvailable,
    string Reason);
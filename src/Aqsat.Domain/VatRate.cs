using Aqsat.Domain.Common;

namespace Aqsat.Domain;

/// <summary>
/// نرخ مالیات بر ارزش افزوده — the VAT rate the agency must charge on its own services
/// (کارمزد خدمات). Versioned exactly like <see cref="AgencyCommissionRate"/>: a rate change is a
/// new row with a new EffectiveFrom, never an in-place update, so the Policy.VatAmount locked at
/// each issuance stays meaningful. The rate is NOT hardcoded in code: 9% before 1400, 10% since,
/// and the budget law can change it every year — a hardcoded percentage would silently mis-bill
/// every policy the moment it changes.
///
/// Agency-wide (not per insurance line): the VAT rate applies to the service, not to the coverage
/// type. No configured row means no VAT is charged — the additive default, so nothing changes
/// until the agency records its rate.
/// </summary>
public class VatRate : AgencyOwnedEntity
{
    /// <summary>درصد مالیات بر ارزش افزوده (e.g. 10 for 10%).</summary>
    public decimal RatePercent { get; set; }

    /// <summary>از تاریخ — inclusive; the rate applies to policies issued on/after this day.</summary>
    public DateOnly EffectiveFrom { get; set; }

    /// <summary>تا تاریخ — inclusive; set when a newer rate row supersedes this one.</summary>
    public DateOnly? EffectiveTo { get; set; }
}

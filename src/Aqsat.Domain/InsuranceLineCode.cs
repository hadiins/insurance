using Aqsat.Domain.Common;

namespace Aqsat.Domain;

/// <summary>docs/TASK-24-POLICY-NUMBER.md §4.1 — how an insurer's numeric line code ("1110") maps
/// to our InsuranceLine, per agency (a code an agency uses for one insurer may mean something else
/// for another).</summary>
public class InsuranceLineCode : AgencyOwnedEntity
{
    public Guid InsuranceLineId { get; set; }
    public InsuranceLine InsuranceLine { get; set; } = default!;

    public string InsurerName { get; set; } = default!;
    public string Code { get; set; } = default!;

    /// <summary>A line can hold several codes (e.g. آتش‌سوزی — ساختمان vs موجودی), so each code can
    /// carry a short title the agency uses to tell them apart. Optional: a line with one code needs none.</summary>
    public string? Title { get; set; }

    /// <summary>The code the issuance form preselects for this line. At most one per
    /// (agency, insurer, line) — enforced by a filtered unique index. When the default row is
    /// removed the next active code takes over.</summary>
    public bool IsDefault { get; set; }

    public bool IsActive { get; set; } = true;
}

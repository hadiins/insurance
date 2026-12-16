namespace Aqsat.Api.Contracts;

/// <summary>One rung of the allowance ladder. Percent is cumulative, not incremental.</summary>
public sealed record AllowanceTierDto(Guid Id, int MinDaysOverdue, decimal Percent, DateOnly EffectiveFrom);

/// <summary>One rung as the agency types it; the server assigns the Id and the AgencyId.</summary>
public sealed record AllowanceTierInput(int MinDaysOverdue, decimal Percent);

/// <summary>Bulk replace of the ladder version effective at this date — a change inserts a new
/// dated version, never edits an existing one.</summary>
public sealed record SetAllowanceLadderRequest(
    DateOnly EffectiveFrom, IReadOnlyList<AllowanceTierInput> Tiers);

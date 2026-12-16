namespace Aqsat.Api.Contracts;

public sealed record VatRateDto(Guid Id, decimal RatePercent, DateOnly EffectiveFrom, DateOnly? EffectiveTo);

/// <summary>Setting a rate never edits an existing row: the open row is closed the day before
/// EffectiveFrom and a new row is inserted, so past Policy.VatAmount values stay meaningful.</summary>
public sealed record SetVatRateRequest(decimal RatePercent, DateOnly EffectiveFrom);

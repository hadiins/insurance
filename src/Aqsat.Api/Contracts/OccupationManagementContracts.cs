namespace Aqsat.Api.Contracts;

public sealed record OccupationDto(Guid Id, string Title, int? ClassTier, int SortOrder, bool IsActive);

public sealed record SaveOccupationRequest(string Title, int? ClassTier, int SortOrder);

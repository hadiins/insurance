namespace Aqsat.Api.Contracts;

/// <summary>UsageCount = how many issued policies already carry this code; it drives the
/// «غیرفعال کنید، حذف نکنید» hint and blocks a delete that would erase the mapping of live history.</summary>
public sealed record InsuranceLineCodeDto(
    Guid Id, Guid InsuranceLineId, string InsuranceLineNameFa, string Code, string? Title,
    bool IsDefault, bool IsActive, int UsageCount);

public sealed record CreateInsuranceLineCodeRequest(
    Guid InsuranceLineId, string Code, string? Title = null, bool IsDefault = false);

public sealed record UpdateInsuranceLineCodeRequest(
    string Code, bool IsActive, string? Title = null, bool IsDefault = false);

public sealed record PolicyNumberFormatDto(
    Guid Id, string InsurerName, string Pattern, string Separator,
    int LineCodeLength, int AgencyCodeLength, int YearDigits, int SerialLength, bool IsStrict);

public sealed record UpdatePolicyNumberFormatRequest(
    string Separator, int LineCodeLength, int AgencyCodeLength, int YearDigits, int SerialLength, bool IsStrict);

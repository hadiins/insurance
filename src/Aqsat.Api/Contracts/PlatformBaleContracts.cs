namespace Aqsat.Api.Contracts;

/// <summary>The platform-wide بله (Bale) settings panel — same audience/shape rule as
/// ApiIrSettingsDto/PlatformPaymentSettingsDto. ApiPublicBaseUrl is not a secret, so unlike a
/// merchant id or API key it is returned and accepted in clear.</summary>
public sealed record PlatformBaleSettingsDto(string? ApiPublicBaseUrl, DateTimeOffset? UpdatedAt);

/// <summary>PUT body. Unlike UpdateApiIrSettingsRequest's write-only-secret contract, an empty/
/// whitespace value here is a real instruction — it CLEARS the stored override and falls back to
/// configuration ("Bale:ApiPublicBaseUrl") — because this is a plain URL with nothing to protect,
/// so there is no ambiguity to resolve by "keep the stored value".</summary>
public sealed record UpdatePlatformBaleSettingsRequest(string? ApiPublicBaseUrl);

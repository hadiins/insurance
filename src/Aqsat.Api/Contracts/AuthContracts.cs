namespace Aqsat.Api.Contracts;

/// <summary>OtpCode and RememberDevice are only read when the user's agency requires two-step
/// login; TrustedDeviceToken is the value a previous verified login returned.</summary>
public sealed record LoginRequest(
    string Mobile, string Password, string? OtpCode = null, bool RememberDevice = false, string? TrustedDeviceToken = null);

/// <summary>TwoFactorRequired: the password was right and an SMS code was sent; Token stays null
/// until the same credentials are posted back with that code.</summary>
public sealed record LoginResponse(
    string? Token, int ExpiresInMinutes, bool TwoFactorRequired = false, string? TrustedDeviceToken = null);

public sealed record OrganizationMembership(Guid OrganizationId, string OrganizationName, string RoleName);

public sealed record MeResponse(
    Guid UserId,
    string DisplayName,
    Guid ActiveOrganizationId,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<OrganizationMembership> Organizations);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

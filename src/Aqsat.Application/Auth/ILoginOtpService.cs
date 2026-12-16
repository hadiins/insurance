namespace Aqsat.Application.Auth;

public enum LoginOtpSendResult
{
    Sent,
    AlreadyPending,
    Failed,
}

/// <summary>Second login step for agencies with OrgSettings.LoginTwoFactorEnabled: a 6-digit SMS
/// code per user, single use, limited guesses, and a resend cooldown that caps SMS cost.</summary>
public interface ILoginOtpService
{
    Task<LoginOtpSendResult> SendAsync(Guid userId, string mobile, Guid agencyId, CancellationToken ct = default);

    bool Verify(Guid userId, string code);
}

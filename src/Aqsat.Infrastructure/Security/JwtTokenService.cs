using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Aqsat.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;

namespace Aqsat.Infrastructure.Security;

/// <summary>
/// Issues a thin identity token: sub + name + exp only. It deliberately does NOT carry
/// organizations/roles/permissions — ScopeResolutionMiddleware resolves those fresh from the
/// database on every request so a permission change takes effect immediately, not only after the
/// token expires.
/// </summary>
public sealed class JwtTokenService(IConfiguration configuration)
{
    public static readonly TimeSpan TrustedDeviceLifetime = TimeSpan.FromDays(30);
    private const string PasswordFingerprintClaim = "pwd";

    public string CreateToken(AppUser user)
    {
        var (key, issuer, audience) = ReadSettings();
        var expiryMinutes = int.Parse(configuration.GetSection("Jwt")["ExpiryMinutes"] ?? "480");

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new Claim("name", user.FullName),
        };

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(expiryMinutes),
            signingCredentials: Credentials(key));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>Remembers a device that passed the login SMS step. Its own audience keeps the bearer
    /// handler from ever accepting it as a session; the password fingerprint revokes it on a password change.</summary>
    public string CreateTrustedDeviceToken(AppUser user)
    {
        var (key, issuer, audience) = ReadSettings();

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new Claim(PasswordFingerprintClaim, PasswordFingerprint(user.PasswordHash)),
        };

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: TrustedDeviceAudience(audience),
            claims: claims,
            expires: DateTime.UtcNow.Add(TrustedDeviceLifetime),
            signingCredentials: Credentials(key));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public bool IsTrustedDevice(string? token, AppUser user)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var (key, issuer, audience) = ReadSettings();
        var parameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = issuer,
            ValidateAudience = true,
            ValidAudience = TrustedDeviceAudience(audience),
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
            ClockSkew = TimeSpan.FromMinutes(1),
        };

        try
        {
            new JwtSecurityTokenHandler().ValidateToken(token, parameters, out var validated);
            return validated is JwtSecurityToken jwt
                && jwt.Subject == user.Id.ToString()
                && jwt.Claims.Any(c => c.Type == PasswordFingerprintClaim && c.Value == PasswordFingerprint(user.PasswordHash));
        }
        catch (SecurityTokenException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private (string Key, string Issuer, string Audience) ReadSettings()
    {
        var section = configuration.GetSection("Jwt");
        var key = section["Key"] ?? throw new InvalidOperationException("Jwt:Key is not configured.");
        var issuer = section["Issuer"] ?? throw new InvalidOperationException("Jwt:Issuer is not configured.");
        var audience = section["Audience"] ?? throw new InvalidOperationException("Jwt:Audience is not configured.");
        return (key, issuer, audience);
    }

    private static SigningCredentials Credentials(string key) =>
        new(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256);

    private static string TrustedDeviceAudience(string audience) => $"{audience}:trusted-device";

    private static string PasswordFingerprint(string passwordHash) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash)))[..16];
}

using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Pace.Application.Accounts;

namespace Pace.Infrastructure.Security;

public sealed class JwtAccessTokenService : IAccessTokenService
{
    public const int LifetimeSeconds = 15 * 60;
    private readonly string issuer;
    private readonly string audience;
    private readonly SymmetricSecurityKey signingKey;
    private readonly TimeProvider clock;
    private readonly JsonWebTokenHandler handler = new();

    public JwtAccessTokenService(IConfiguration configuration, TimeProvider clock)
    {
        this.clock = clock;
        issuer = Required(configuration, "Jwt:Issuer");
        audience = Required(configuration, "Jwt:Audience");
        var encodedKey = Required(configuration, "Jwt:SigningKey");
        Span<byte> key = stackalloc byte[128];
        Span<byte> emailKey = stackalloc byte[128];
        try
        {
            if (!Convert.TryFromBase64String(encodedKey, key, out var length) || length < 32)
            {
                throw new InvalidOperationException("Jwt:SigningKey must be Base64 encoding 32 to 128 random bytes.");
            }

            if (Convert.TryFromBase64String(configuration["EmailVerification:HmacKey"] ?? "", emailKey, out var emailLength) &&
                CryptographicOperations.FixedTimeEquals(key[..length], emailKey[..emailLength]))
            {
                throw new InvalidOperationException("JWT signing and email verification require separate keys.");
            }
            signingKey = new SymmetricSecurityKey(key[..length].ToArray());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(emailKey);
        }
    }

    public LoginResponse Create(Guid userId, Guid sessionId)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var token = handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddSeconds(LifetimeSeconds),
            SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = userId.ToString("D"),
                ["sid"] = sessionId.ToString("D"),
                [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N")
            }
        });
        return new LoginResponse(token, "Bearer", LifetimeSeconds);
    }

    public TokenValidationParameters CreateValidationParameters() => new()
    {
        RequireSignedTokens = true,
        RequireExpirationTime = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = signingKey,
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ValidateIssuer = true,
        ValidIssuer = issuer,
        ValidateAudience = true,
        ValidAudience = audience,
        IgnoreTrailingSlashWhenValidatingAudience = false,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(15)
    };

    private static string Required(IConfiguration configuration, string name) =>
        configuration[name] is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Required JWT setting {name} is missing.");
}

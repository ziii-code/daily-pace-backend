using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using Pace.Application.Accounts;

namespace Pace.Infrastructure.Security;

internal sealed class PasswordResetSecrets(VerificationCodeProtector protector) : IPasswordResetSecrets
{
    public bool IsConfigured => protector.IsConfigured;

    public byte[] CodeDigest(Guid userId, Guid challengeId, string code) =>
        protector.DigestForPurpose("password-reset-code", userId, challengeId, code);

    public byte[] GrantDigest(Guid userId, Guid challengeId, string token) =>
        protector.DigestForPurpose("password-reset-grant", userId, challengeId, token);

    public string GenerateGrant(Guid challengeId)
    {
        var bytes = RandomNumberGenerator.GetBytes(48);
        challengeId.TryWriteBytes(bytes.AsSpan(32));
        return Base64UrlEncoder.Encode(bytes);
    }

    public bool TryReadChallenge(string token, out Guid challengeId)
    {
        challengeId = default;
        if (token.Length != 64 || token.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_')))
        {
            return false;
        }

        var bytes = Base64UrlEncoder.DecodeBytes(token);
        challengeId = new Guid(bytes.AsSpan(32));
        return challengeId != Guid.Empty;
    }
}

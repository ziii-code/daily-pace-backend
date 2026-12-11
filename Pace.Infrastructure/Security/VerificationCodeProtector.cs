using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Pace.Application.Accounts;

namespace Pace.Infrastructure.Security;

internal sealed class VerificationCodeProtector : IVerificationCodeProtector
{
    private readonly byte[]? key;

    public VerificationCodeProtector(string? encodedKey, ILogger<VerificationCodeProtector> logger)
    {
        Span<byte> candidate = stackalloc byte[128];
        if (encodedKey is not null &&
            Convert.TryFromBase64String(encodedKey, candidate, out var length) && length >= 32)
        {
            key = candidate[..length].ToArray();
        }
        CryptographicOperations.ZeroMemory(candidate);

        if (key is null)
        {
            logger.LogWarning("Email verification is disabled because its HMAC key is missing or invalid.");
        }
    }

    public bool IsConfigured => key is not null;

    public byte[] Digest(Guid userId, Guid challengeId, string code) =>
        DigestForPurpose("email-verification", userId, challengeId, code);

    internal byte[] DigestForPurpose(string purpose, Guid userId, Guid challengeId, string value) =>
        HMACSHA256.HashData(key ?? throw new InvalidOperationException("Email verification is disabled."),
            Encoding.ASCII.GetBytes($"daily-pace:{purpose}:v1:{userId:N}:{challengeId:N}:{value}"));
}

using System.Buffers.Text;
using System.Security.Cryptography;

namespace Pace.Application.Accounts;

public sealed record BrowserSessionResponse(AccountProfile Profile, string CsrfToken, DateTimeOffset ExpiresAt)
{
    public override string ToString() => nameof(BrowserSessionResponse);
}

public sealed record BrowserSessionIssue(string Credential, BrowserSessionResponse Session)
{
    public override string ToString() => nameof(BrowserSessionIssue);
}

public sealed record BrowserSessionIdentity(Guid SessionId, AccountProfile Profile, DateTime ExpiresAt);

public interface IBrowserSessionStore
{
    Task<BrowserSessionIdentity?> FindAsync(byte[] digest, DateTime now, CancellationToken cancellationToken);
}

public static class BrowserSessionSecrets
{
    public static string Create() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static bool IsEncodedSecret(string? value) =>
        value is { Length: 43 } && "AEIMQUYcgkosw048".Contains(value[^1]) &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    public static byte[] Digest(string credential) =>
        HMACSHA256.HashData(Base64Url.DecodeFromChars(credential), "DailyPace/browser-session/digest/v1"u8);

    public static string Csrf(string credential) => Base64Url.EncodeToString(
        HMACSHA256.HashData(Base64Url.DecodeFromChars(credential), "DailyPace/browser-session/csrf/v1"u8));

    public static bool VerifyCsrf(string credential, string? supplied) =>
        IsEncodedSecret(supplied) && CryptographicOperations.FixedTimeEquals(
            HMACSHA256.HashData(Base64Url.DecodeFromChars(credential), "DailyPace/browser-session/csrf/v1"u8),
            Base64Url.DecodeFromChars(supplied!));
}

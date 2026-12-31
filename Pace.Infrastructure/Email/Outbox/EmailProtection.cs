using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Pace.Infrastructure.Email.Outbox;

public sealed class EmailOptions
{
    public bool Enabled { get; init; }
    public int PollSeconds { get; init; } = 5;
    public int BatchSize { get; init; } = 20;
    public int MaxConcurrency { get; init; } = 4;
    public int LeaseSeconds { get; init; } = 60;
    public int MaxAttempts { get; init; } = 5;
    public int MaxPendingPerPurpose { get; init; } = 128;
    public int MaxActiveDeliveries { get; init; } = 1000;
    public int RetentionDays { get; init; } = 7;

    public static EmailOptions Read(IConfiguration config)
    {
        var value = config.GetSection("EmailOutbox").Get<EmailOptions>() ?? new();
        if (value.PollSeconds is < 1 or > 30 || value.BatchSize is < 1 or > 100 ||
            value.MaxConcurrency is < 1 or > 16 || value.LeaseSeconds is < 30 or > 120 ||
            value.MaxAttempts is < 1 or > 5 || value.MaxPendingPerPurpose is < 1 or > 128 ||
            value.MaxActiveDeliveries is < 1 or > 1000 || value.RetentionDays is < 1 or > 7)
            throw new InvalidOperationException("Invalid email outbox limits.");
        return value;
    }
}

internal sealed record EmailPayload(string Email, string? Name = null, string? Code = null)
{
    public override string ToString() => "[redacted]";
}

internal sealed class EmailProtection
{
    private readonly Dictionary<string, byte[]> keys = new(StringComparer.Ordinal);
    private readonly string active;

    public EmailProtection(IConfiguration config)
    {
        active = config["EmailOutbox:ActiveKeyId"] ?? "";
        foreach (var section in config.GetSection("EmailOutbox:Keys").GetChildren())
        {
            var key = new byte[32];
            if (section.Key.Length is < 1 or > 32 || section.Key.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') ||
                !Convert.TryFromBase64String(section.Value ?? "", key, out var length) || length != key.Length ||
                key.All(b => b == key[0]) || keys.Values.Any(k => k.SequenceEqual(key)) ||
                new[] { "Jwt:SigningKey", "EmailVerification:HmacKey", "WebPush:PrivateKey", "EmailVerification:Mailgun:ApiKey" }
                    .Any(name => Matches(config[name], key)))
                throw new InvalidOperationException("Invalid or reused email encryption key.");
            keys.Add(section.Key, key);
        }
        if (!keys.ContainsKey(active)) throw new InvalidOperationException("Missing active email encryption key.");
    }

    private static bool Matches(string? encoded, byte[] key)
    {
        Span<byte> decoded = stackalloc byte[32];
        return encoded != null && Convert.TryFromBase64String(encoded.Replace('-', '+').Replace('_', '/').PadRight(44, '='),
            decoded, out int length) && length == 32 && CryptographicOperations.FixedTimeEquals(decoded, key);
    }

    private static byte[] Metadata(EmailWork row)
    {
        var mail = row as OutgoingEmail;
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1, IsDelivery = mail != null, row.Id, row.KeyId, row.Purpose,
            Created = row.CreatedAt.Ticks / 10, Expires = row.ExpiresAt.Ticks / 10,
            Owner = mail?.UserId, Challenge = mail?.ChallengeId, Deduplication = mail?.DeduplicationKey
        });
    }

    public void Seal(EmailWork row, EmailPayload payload)
    {
        // Match MySQL datetime(6) before authenticating timestamps.
        row.CreatedAt = row.CreatedAt.AddTicks(-(row.CreatedAt.Ticks % 10));
        row.ExpiresAt = row.ExpiresAt.AddTicks(-(row.ExpiresAt.Ticks % 10));
        row.KeyId = active;
        row.Nonce = RandomNumberGenerator.GetBytes(12);
        row.Tag = new byte[16];
        var plain = JsonSerializer.SerializeToUtf8Bytes(payload);
        try
        {
            row.Ciphertext = new byte[plain.Length];
            using var cipher = new AesGcm(keys[active], 16);
            cipher.Encrypt(row.Nonce, plain, row.Ciphertext, row.Tag, Metadata(row));
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public EmailPayload Open(EmailWork row)
    {
        if (!keys.TryGetValue(row.KeyId ?? "", out var key)) throw new MissingEmailKeyException();
        if (row.Nonce?.Length != 12 || row.Tag?.Length != 16 || row.Ciphertext is null)
            throw new CryptographicException();
        var plain = new byte[row.Ciphertext.Length];
        try
        {
            using var cipher = new AesGcm(key, 16);
            cipher.Decrypt(row.Nonce, row.Ciphertext, row.Tag, plain, Metadata(row));
            return JsonSerializer.Deserialize<EmailPayload>(plain) ?? throw new CryptographicException();
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}

internal sealed class MissingEmailKeyException : Exception;

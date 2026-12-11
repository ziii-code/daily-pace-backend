namespace Pace.Domain.Entities;

public sealed class PasswordResetChallenge
{
    private PasswordResetChallenge() { }

    public PasswordResetChallenge(Guid id, Guid userId, byte[] codeDigest, DateTime now)
    {
        Id = id;
        UserId = userId;
        CodeDigest = codeDigest;
        CreatedAt = now;
        ExpiresAt = now.AddMinutes(10);
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public byte[] CodeDigest { get; private set; } = null!;
    public DateTime CreatedAt { get; private set; }
    public DateTime ExpiresAt { get; private set; }
    public int IncorrectAttempts { get; private set; }
    public DateTime? CodeUsedAt { get; private set; }
    public DateTime? InvalidatedAt { get; private set; }
    public byte[]? GrantDigest { get; private set; }
    public DateTime? GrantExpiresAt { get; private set; }
    public DateTime? GrantUsedAt { get; private set; }

    public bool CanVerifyCode(DateTime now) =>
        InvalidatedAt is null && CodeUsedAt is null && ExpiresAt > now && IncorrectAttempts < 5;

    public bool CanRedeemGrant(DateTime now) =>
        InvalidatedAt is null && GrantUsedAt is null && GrantDigest is not null && GrantExpiresAt > now;

    public void RegisterIncorrectAttempt() => IncorrectAttempts++;
    public void Invalidate(DateTime now) => InvalidatedAt ??= now;

    public void IssueGrant(byte[] digest, DateTime now)
    {
        CodeUsedAt = now;
        GrantDigest = digest;
        GrantExpiresAt = now.AddMinutes(10);
    }

    public void ConsumeGrant(DateTime now) => GrantUsedAt = now;
}

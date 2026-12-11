namespace Pace.Domain.Entities;

public sealed class EmailVerificationCode
{
    private EmailVerificationCode() { }

    public EmailVerificationCode(Guid id, Guid userId, byte[] codeHash, DateTime now, bool isResend)
    {
        Id = id;
        UserId = userId;
        CodeHash = codeHash;
        CreatedAt = now;
        ExpiresAt = now.AddMinutes(10);
        IsResend = isResend;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public byte[] CodeHash { get; private set; } = null!;
    public DateTime CreatedAt { get; private set; }
    public DateTime ExpiresAt { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTime? UsedAt { get; private set; }
    public DateTime? InvalidatedAt { get; private set; }
    public bool IsResend { get; private set; }

    public bool IsUsable(DateTime now) =>
        UsedAt is null && InvalidatedAt is null && now < ExpiresAt && AttemptCount < 5;

    public void Invalidate(DateTime now)
    {
        if (UsedAt is null && InvalidatedAt is null)
        {
            InvalidatedAt = now;
        }
    }

    public void RecordIncorrectAttempt(DateTime now)
    {
        AttemptCount++;
        if (AttemptCount == 5)
        {
            Invalidate(now);
        }
    }

    public void Consume(DateTime now) => UsedAt = now;
}

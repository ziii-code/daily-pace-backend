namespace Pace.Domain.Entities;

public sealed class RefreshToken
{
    private RefreshToken() { }

    public RefreshToken(UserSession session, byte[] digest, DateTime now)
    {
        Id = Guid.NewGuid();
        SessionId = session.Id;
        TokenHash = digest;
        CreatedAt = now;
        ExpiresAt = session.ExpiresAt;
    }

    public Guid Id { get; private set; }
    public Guid SessionId { get; private set; }
    public byte[] TokenHash { get; private set; } = null!;
    public DateTime CreatedAt { get; private set; }
    public DateTime ExpiresAt { get; private set; }
    public DateTime? ConsumedAt { get; private set; }
    public DateTime? RevokedAt { get; private set; }
    public Guid? ReplacedByTokenId { get; private set; }

    public void RotateTo(RefreshToken replacement, DateTime now)
    {
        ConsumedAt = now;
        ReplacedByTokenId = replacement.Id;
    }
}

namespace Pace.Domain.Entities;

public sealed class UserSession
{
    private UserSession() { }

    public UserSession(Guid userId, DateTime now, byte[]? browserCredentialHash = null)
    {
        Id = Guid.NewGuid();
        UserId = userId;
        CreatedAt = LastActivityAt = now;
        ExpiresAt = now.AddDays(30);
        BrowserCredentialHash = browserCredentialHash;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime ExpiresAt { get; private set; }
    public DateTime LastActivityAt { get; private set; }
    public DateTime? RevokedAt { get; private set; }
    public string? RevocationReason { get; private set; }
    public byte[]? BrowserCredentialHash { get; private set; }

    public bool IsActiveAt(DateTime now) => RevokedAt is null && now < ExpiresAt;
    public void RecordActivity(DateTime now) => LastActivityAt = now;
}

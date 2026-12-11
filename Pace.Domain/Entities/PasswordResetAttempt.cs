namespace Pace.Domain.Entities;

public sealed class PasswordResetAttempt
{
    private PasswordResetAttempt() { }

    public PasswordResetAttempt(Guid userId, DateTime now)
    {
        Id = Guid.NewGuid();
        UserId = userId;
        CreatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime CreatedAt { get; private set; }
}

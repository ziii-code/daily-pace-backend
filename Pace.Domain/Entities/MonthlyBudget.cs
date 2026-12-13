namespace Pace.Domain.Entities;

public sealed class MonthlyBudget
{
    private MonthlyBudget() { }

    public MonthlyBudget(Guid userId, Guid submissionId, DateOnly month, string currency, decimal amount, DateTime now)
    {
        Id = Guid.NewGuid();
        UserId = userId;
        ClientSubmissionId = submissionId;
        Month = month;
        Currency = currency;
        SubmissionAmount = amount;
        CreatedAt = UpdatedAt = now;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid ClientSubmissionId { get; private set; }
    public DateOnly Month { get; private set; }
    public string Currency { get; private set; } = "";
    public decimal SubmissionAmount { get; private set; }
    public DateOnly? ArchivedOn { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public void Touch(DateTime now) => UpdatedAt = now;
    public void Archive(DateOnly effectiveOn, DateTime now)
    {
        ArchivedOn = effectiveOn;
        Touch(now);
    }
}

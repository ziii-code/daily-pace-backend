namespace Pace.Domain.Entities;

public sealed class NoSpendDay(Guid userId, DateOnly date, DateTime confirmedAt)
{
    public Guid UserId { get; private set; } = userId;
    public DateOnly Date { get; private set; } = date;
    public DateTime ConfirmedAt { get; private set; } = confirmedAt;
}

public sealed class FinancialNotification(
    Guid id, Guid userId, string kind, string eventKey, DateOnly periodDate, string? currency, int? milestone,
    DateTime createdAt)
{
    public Guid Id { get; private set; } = id;
    public Guid UserId { get; private set; } = userId;
    public string Kind { get; private set; } = kind;
    public string EventKey { get; private set; } = eventKey;
    public DateOnly PeriodDate { get; private set; } = periodDate;
    public string? Currency { get; private set; } = currency;
    public int? Milestone { get; private set; } = milestone;
    public DateTime CreatedAt { get; private set; } = createdAt;
    public Guid? ReminderId { get; init; }
    public Guid? SavingsPlanId { get; init; }
    public NotificationSummary? Summary { get; private set; }
    public void SetSummary(NotificationSummary summary) => Summary ??= summary;
    public DateTime? ReadAt { get; private set; }

    public void MarkRead(DateTime now) => ReadAt ??= now;
}

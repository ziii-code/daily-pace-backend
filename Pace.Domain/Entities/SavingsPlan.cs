namespace Pace.Domain.Entities;

public sealed class SavingsPlan
{
    public const string TargetBased = "target_based";
    public const string General = "general";
    public const string Daily = "daily";
    public const string Weekly = "weekly";
    public const string Monthly = "monthly";
    public const string Flexible = "flexible";
    public const int NameMaxLength = 100;

    private SavingsPlan() { }

    public SavingsPlan(Guid owner, Guid submission, byte[] digest, string type, string name, string currency,
        decimal? targetAmount, DateOnly? targetDate, decimal? expectedAmount, DateOnly startDate,
        string frequency, decimal initialSaved, TimeOnly reminderTime, DateTime createdAt)
    {
        Id = Guid.NewGuid();
        UserId = owner;
        ClientSubmissionId = submission;
        SubmissionDigest = digest;
        Type = type;
        Name = name;
        Currency = currency;
        TargetAmount = targetAmount;
        TargetDate = targetDate;
        ExpectedContributionAmount = expectedAmount;
        StartDate = startDate;
        Frequency = frequency;
        InitialSavedAmount = initialSaved;
        ReminderTime = reminderTime;
        CreatedAt = createdAt;
        if (targetAmount.HasValue && initialSaved >= targetAmount.Value)
            CompletedOn = startDate;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid ClientSubmissionId { get; private set; }
    public byte[] SubmissionDigest { get; private set; } = [];
    public string Type { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Currency { get; private set; } = "";
    public decimal? TargetAmount { get; private set; }
    public DateOnly? TargetDate { get; private set; }
    public decimal? ExpectedContributionAmount { get; private set; }
    public DateOnly StartDate { get; private set; }
    public string Frequency { get; private set; } = "";
    public decimal InitialSavedAmount { get; private set; }
    public TimeOnly ReminderTime { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateOnly? CompletedOn { get; private set; }

    public void ConfigureReminder(TimeOnly time) => ReminderTime = time;

    public void RecordCompletion(decimal saved, DateOnly date)
    {
        if (!CompletedOn.HasValue && TargetAmount is { } target && saved >= target)
            CompletedOn = date;
    }
}

public sealed class SavingsContribution
{
    private SavingsContribution() { }

    public SavingsContribution(SavingsPlan plan, Guid submission, byte[] digest, decimal amount,
        DateOnly date, string? notes, DateTime createdAt)
    {
        Id = Guid.NewGuid();
        UserId = plan.UserId;
        PlanId = plan.Id;
        ClientSubmissionId = submission;
        SubmissionDigest = digest;
        Amount = amount;
        ContributionDate = date;
        Notes = notes;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid PlanId { get; private set; }
    public Guid ClientSubmissionId { get; private set; }
    public byte[] SubmissionDigest { get; private set; } = [];
    public decimal Amount { get; private set; }
    public DateOnly ContributionDate { get; private set; }
    public string? Notes { get; private set; }
    public DateTime CreatedAt { get; private set; }
}

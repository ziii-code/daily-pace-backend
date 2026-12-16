namespace Pace.Domain.Entities;

public sealed class OpeningFunds
{
    private OpeningFunds() { }

    public OpeningFunds(Guid owner, Guid submission, byte[] digest, string currency, string label, decimal amount,
        DateOnly date, DateTime now)
    {
        Id = Guid.NewGuid();
        UserId = owner;
        ClientSubmissionId = submission;
        SubmissionDigest = digest;
        Currency = currency;
        Update(label, amount, date, now);
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid ClientSubmissionId { get; private set; }
    public byte[] SubmissionDigest { get; private set; } = [];
    public string Currency { get; private set; } = "";
    public string Label { get; private set; } = "";
    public decimal Amount { get; private set; }
    public DateOnly EffectiveOn { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? ArchivedAt { get; private set; }

    public void Update(string label, decimal amount, DateOnly date, DateTime now)
    {
        Label = label;
        Amount = amount;
        EffectiveOn = date;
        UpdatedAt = now;
    }

    public void Archive(DateTime now) => ArchivedAt ??= now;
}

using Pace.Domain.Preferences;

namespace Pace.Domain.Entities;

public sealed class Income
{
    private Income() { }

    public Income(Guid userId, Guid clientSubmissionId, byte[] submissionDigest, string currency,
        IncomeDetails details, DateTime now)
    {
        if (userId == Guid.Empty || clientSubmissionId == Guid.Empty || submissionDigest.Length != 32 ||
            !RegionalPreferences.IsSupportedCurrency(currency))
            throw new ArgumentException("Invalid income identity or currency.");

        Id = Guid.NewGuid();
        UserId = userId;
        ClientSubmissionId = clientSubmissionId;
        SubmissionDigest = (byte[])submissionDigest.Clone();
        Currency = currency;
        CreatedAt = UpdatedAt = now;
        Update(details, now);
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid ClientSubmissionId { get; private set; }
    public byte[] SubmissionDigest { get; private set; } = [];
    public Guid CategoryId { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = "";
    public DateOnly IncomeDate { get; private set; }
    public string PaymentMethod { get; private set; } = "";
    public string? Description { get; private set; }
    public string? Notes { get; private set; }
    public string? SourceName { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? DeletedAt { get; private set; }

    public void Update(IncomeDetails details, DateTime now)
    {
        if (DeletedAt.HasValue || !TransactionRules.IsValidAmount(details.Amount) || details.CategoryId == Guid.Empty ||
            details.IncomeDate < TransactionRules.EarliestDate || !TransactionRules.PaymentMethods.Contains(details.PaymentMethod, StringComparer.Ordinal) ||
            details.Description?.Length > TransactionRules.DescriptionMaxLength || details.Notes?.Length > TransactionRules.NotesMaxLength)
            throw new ArgumentException("Invalid income details.");

        if (details == new IncomeDetails(CategoryId, Amount, IncomeDate, PaymentMethod, Description, Notes, SourceName))
            return;

        CategoryId = details.CategoryId;
        Amount = details.Amount;
        IncomeDate = details.IncomeDate;
        PaymentMethod = details.PaymentMethod;
        Description = details.Description;
        Notes = details.Notes;
        SourceName = details.SourceName;
        UpdatedAt = now;
    }

    public void Delete(DateTime now)
    {
        if (DeletedAt.HasValue)
            return;

        DeletedAt = UpdatedAt = now < CreatedAt ? CreatedAt : now;
    }
}

public sealed record IncomeDetails(Guid CategoryId, decimal Amount, DateOnly IncomeDate, string PaymentMethod,
    string? Description, string? Notes, string? SourceName = null);

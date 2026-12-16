using Pace.Domain.Preferences;

namespace Pace.Domain.Entities;

public sealed class Expense
{
    public const decimal MaxAmount = TransactionRules.MaxAmount;
    public const int DescriptionMaxLength = TransactionRules.DescriptionMaxLength;
    public const int NotesMaxLength = TransactionRules.NotesMaxLength;
    public static readonly DateOnly EarliestDate = TransactionRules.EarliestDate;
    public static IReadOnlyList<string> PaymentMethods => TransactionRules.PaymentMethods;

    private Expense() { }

    public Expense(Guid userId, Guid clientSubmissionId, byte[] submissionDigest, string currency,
        ExpenseDetails details, DateTime now)
    {
        if (userId == Guid.Empty || clientSubmissionId == Guid.Empty || submissionDigest.Length != 32 ||
            !RegionalPreferences.IsSupportedCurrency(currency))
            throw new ArgumentException("Invalid expense identity or currency.");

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
    public DateOnly ExpenseDate { get; private set; }
    public string PaymentMethod { get; private set; } = "";
    public string? Description { get; private set; }
    public string? Notes { get; private set; }
    public Guid? IncomeSourceId { get; private set; }
    public Guid? OpeningFundsId { get; private set; }
    public Guid? BudgetId { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public DateTime? DeletedAt { get; private set; }

    public static bool IsValidAmount(decimal amount) => TransactionRules.IsValidAmount(amount);

    public void Update(ExpenseDetails details, DateTime now)
    {
        if (DeletedAt.HasValue || !IsValidAmount(details.Amount) || details.CategoryId == Guid.Empty ||
            details.ExpenseDate < EarliestDate || !PaymentMethods.Contains(details.PaymentMethod, StringComparer.Ordinal) ||
            details.Description?.Length > DescriptionMaxLength || details.Notes?.Length > NotesMaxLength ||
            new[] { details.IncomeSourceId, details.OpeningFundsId, details.BudgetId }.Count(id => id.HasValue) > 1)
            throw new ArgumentException("Invalid expense details.");

        if (details == new ExpenseDetails(CategoryId, Amount, ExpenseDate, PaymentMethod, Description, Notes,
                IncomeSourceId, OpeningFundsId, BudgetId))
            return;

        CategoryId = details.CategoryId;
        Amount = details.Amount;
        ExpenseDate = details.ExpenseDate;
        PaymentMethod = details.PaymentMethod;
        Description = details.Description;
        Notes = details.Notes;
        IncomeSourceId = details.IncomeSourceId;
        OpeningFundsId = details.OpeningFundsId;
        BudgetId = details.BudgetId;
        UpdatedAt = now;
    }

    public void Delete(DateTime now)
    {
        if (DeletedAt.HasValue)
            return;

        DeletedAt = UpdatedAt = now < CreatedAt ? CreatedAt : now;
    }
}

public sealed record ExpenseDetails(Guid CategoryId, decimal Amount, DateOnly ExpenseDate, string PaymentMethod,
    string? Description, string? Notes, Guid? IncomeSourceId = null, Guid? OpeningFundsId = null, Guid? BudgetId = null);

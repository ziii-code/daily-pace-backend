namespace Pace.Domain.Entities;

public static class TransactionRules
{
    public const decimal MaxAmount = 9_999_999_999_999_999.99m;
    public const int DescriptionMaxLength = 200;
    public const int NotesMaxLength = 500;
    public static readonly DateOnly EarliestDate = new(1000, 1, 1);
    public static IReadOnlyList<string> PaymentMethods { get; } =
        Array.AsReadOnly(new[] { "cash", "card", "bank_transfer", "mobile_money", "other" });

    public static bool IsValidAmount(decimal amount) =>
        amount > 0 && amount <= MaxAmount && decimal.Round(amount, 2) == amount;
}

namespace Pace.Domain.Entities;

public sealed class FinancialCategory
{
    public const string Expense = "expense";
    public const string Income = "income";
    public const int NameMaxLength = 60;

    public static IReadOnlyList<string> SupportedIcons { get; } = Array.AsReadOnly(new[]
    {
        "utensils", "bus", "shopping-basket", "fuel", "smartphone", "house", "zap", "heart-pulse",
        "graduation-cap", "shopping-bag", "film", "heart-handshake", "users", "repeat", "plane",
        "credit-card", "sparkles", "ellipsis", "briefcase", "store", "laptop", "wallet", "gift",
        "trending-up", "star", "undo-2", "coins", "tag"
    });

    private FinancialCategory() { }

    public FinancialCategory(Guid userId, string name, string type, string icon, string color, DateTime now)
    {
        if (userId == Guid.Empty || !IsValidType(type))
            throw new ArgumentException("A category requires an owner and a supported type.");

        Id = Guid.NewGuid();
        UserId = userId;
        Type = type;
        CreatedAt = UpdatedAt = now;
        Update(name, icon, color, now);
    }

    public Guid Id { get; private set; }
    public Guid? UserId { get; private set; }
    public string Name { get; private set; } = "";
    public string NormalizedName { get; private set; } = "";
    public string Type { get; private set; } = "";
    public string Icon { get; private set; } = "";
    public string Color { get; private set; } = "";
    public bool IsSystem { get; private set; }
    public bool IsArchived { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public static bool IsValidName(string? name) => name?.Trim().Length is > 0 and <= NameMaxLength;
    public static bool IsValidType(string? type) => type is Expense or Income;
    public static bool IsValidIcon(string? icon) => SupportedIcons.Contains(icon, StringComparer.Ordinal);
    public static bool IsValidColor(string? color) => color is { Length: 7 } && color[0] == '#' &&
        color.Skip(1).All(char.IsAsciiHexDigit);
    public static string NormalizeName(string name) => name.Trim().ToUpperInvariant();

    public void Update(string name, string icon, string color, DateTime now)
    {
        EnsureCustom();
        if (!IsValidName(name) || !IsValidIcon(icon) || !IsValidColor(color))
            throw new ArgumentException("The category name, icon or color is invalid.");

        name = name.Trim();
        color = color.ToUpperInvariant();
        if (Name == name && Icon == icon && Color == color)
            return;

        Name = name;
        NormalizedName = NormalizeName(name);
        Icon = icon;
        Color = color;
        UpdatedAt = now;
    }

    public void SetArchived(bool archived, DateTime now)
    {
        EnsureCustom();
        if (IsArchived != archived)
        {
            IsArchived = archived;
            UpdatedAt = now;
        }
    }

    private void EnsureCustom()
    {
        if (IsSystem || UserId is null)
            throw new InvalidOperationException("System categories are shared and cannot be changed.");
    }
}

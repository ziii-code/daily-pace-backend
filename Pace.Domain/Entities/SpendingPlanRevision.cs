namespace Pace.Domain.Entities;

// A shared sequence orders same-day budget and allowance changes.
public sealed class SpendingPlanRevision
{
    public const string None = "none";
    public const string Manual = "manual";
    public const string Automatic = "automatic";

    private SpendingPlanRevision() { }

    public long Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid? BudgetId { get; private set; }
    public DateOnly EffectiveOn { get; private set; }
    public DateOnly MonthAtChange { get; private set; }
    public string? Mode { get; private set; }
    public string? Currency { get; private set; }
    public decimal? Amount { get; private set; }
    public bool RolloverEnabled { get; private set; }
    public decimal SpentAtChange { get; private set; }

    public static SpendingPlanRevision Budget(MonthlyBudget budget, DateOnly effectiveOn, decimal amount, decimal spent) =>
        new() { UserId = budget.UserId, BudgetId = budget.Id, EffectiveOn = effectiveOn, MonthAtChange = budget.Month,
            Currency = budget.Currency, Amount = amount, SpentAtChange = spent };

    public static SpendingPlanRevision Allowance(Guid owner, DateOnly effectiveOn, string mode, string? currency,
        decimal? amount, bool rollover, decimal spent) =>
        new() { UserId = owner, EffectiveOn = effectiveOn, MonthAtChange = new(effectiveOn.Year, effectiveOn.Month, 1),
            Mode = mode, Currency = currency, Amount = amount, RolloverEnabled = rollover, SpentAtChange = spent };
}

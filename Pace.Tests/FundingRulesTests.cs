using Pace.Application.Budgets;
using Pace.Application.Finances;
using Pace.Domain.Entities;

namespace Pace.Tests;

public sealed class FundingRulesTests
{
    [Fact]
    public void Reservation_uses_the_greater_commitment_until_the_revision_is_effective()
    {
        var day = new DateOnly(2026, 12, 10);
        var budget = new MonthlyBudget(Guid.NewGuid(), Guid.NewGuid(), AllowanceCalculator.MonthStart(day),
            "NGN", 150m, DateTime.UnixEpoch, "Living expenses", Guid.NewGuid());
        var initial = SpendingPlanRevision.Budget(budget, day, 150m, 0m);
        var decrease = SpendingPlanRevision.Budget(budget, day.AddDays(1), 100m, 7m);
        Assert.Equal(143m, FundingRules.Reservation(budget, [initial, decrease], day, 7m));
        Assert.Equal(93m, FundingRules.Reservation(budget, [initial, decrease], day.AddDays(1), 7m));
        Assert.Equal(193m, FundingRules.Reservation(budget, [initial, decrease], day, 7m, 200m));
        Assert.Equal(0m, FundingRules.Reservation(budget, [initial], day, 151m));
        Assert.Equal(0m, FundingRules.Reservation(budget, [initial], day.AddMonths(1), 7m));
        budget.Archive(day.AddDays(1), DateTime.UnixEpoch);
        Assert.Equal(0m, FundingRules.Reservation(budget, [initial, decrease], day, 7m));
    }

    [Fact]
    public void Funded_automatic_target_counts_budget_expenses_while_manual_counts_all_same_currency()
    {
        var day = new DateOnly(2026, 12, 1);
        var owner = Guid.NewGuid();
        var budget = new MonthlyBudget(owner, Guid.NewGuid(), day, "NGN", 310m, DateTime.UnixEpoch, "Living",
            Guid.NewGuid());
        var initial = SpendingPlanRevision.Budget(budget, day, 310m, 0m);
        var spending = new DailyRecordedExpense[] { new(day, "NGN", 4m, budget.Id), new(day, "NGN", 5m), new(day, "USD", 9m) };
        var auto = SpendingPlanRevision.Allowance(owner, day, "automatic", "NGN", null, true, 0m);
        var manual = SpendingPlanRevision.Allowance(owner, day, "manual", "NGN", 400m, false, 0m);
        var automatic = AllowanceCalculator.Calculate(new([budget], [initial, auto], spending), day, day.AddDays(1), "NGN");
        Assert.Equal(("budget", "4.00", "6.00"), (automatic[0].SpendingScope, automatic[0].Spent, automatic[0].Remaining));
        Assert.Equal("16.00", automatic[1].DailyLimit);
        var target = Assert.Single(AllowanceCalculator.Calculate(new([budget], [initial, manual], spending), day, day, "NGN"));
        Assert.Equal(("account", "9.00", "400.00"), (target.SpendingScope, target.Spent, target.DailyLimit));
    }
}

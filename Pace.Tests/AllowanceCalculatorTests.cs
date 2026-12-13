using Pace.Application.Budgets;
using Pace.Domain.Entities;

namespace Pace.Tests;

public sealed class AllowanceCalculatorTests
{
    private static readonly Guid Owner = Guid.NewGuid();

    [Theory]
    [InlineData(2026, 4, 30)]
    [InlineData(2026, 12, 31)]
    [InlineData(2027, 2, 28)]
    [InlineData(2028, 2, 29)]
    public void Automatic_targets_allocate_exact_minor_units_in_chronological_order(int year, int month, int days)
    {
        var first = new DateOnly(year, month, 1);
        var budget = Plan(first, 100m);
        var settings = SpendingPlanRevision.Allowance(Owner, first, "automatic", "NGN", null, false, 0);
        var data = new PlanData([budget], [SpendingPlanRevision.Budget(budget, first, 100m, 0), settings], []);
        var rows = AllowanceCalculator.Calculate(data, first, first.AddDays(days - 1), "USD");
        var amounts = rows.Select(row => decimal.Parse(row.BaseAllowance!, System.Globalization.CultureInfo.InvariantCulture)).ToArray();

        Assert.Equal(days, rows.Count);
        Assert.All(rows, row => Assert.Equal("NGN", row.Currency));
        Assert.Equal(100m, amounts.Sum());
        Assert.True(amounts[0] >= amounts[^1]);
        Assert.InRange(amounts[0] - amounts[^1], 0m, 0.01m);
    }

    [Fact]
    public void Full_month_and_partial_month_use_frozen_budget_inputs()
    {
        var first = new DateOnly(2026, 4, 1);
        var today = first.AddDays(15);
        var budget = Plan(first, 150000m);
        var initial = SpendingPlanRevision.Allowance(Owner, first, "automatic", "NGN", null, false, 0);
        var created = SpendingPlanRevision.Budget(budget, first, 150000m, 0);
        var baseline = new PlanData([budget], [created, initial], []);

        Assert.Equal("5000.00", AllowanceCalculator.Calculate(baseline, first, first, "NGN")[0].BaseAllowance);

        var updated = SpendingPlanRevision.Budget(budget, today, 90000m, 30000m);
        var corrected = new PlanData([budget], [created, initial, updated], [new(first, "NGN", 40000m)]);
        var rows = AllowanceCalculator.Calculate(corrected, today.AddDays(-1), today, "NGN");
        Assert.Equal("5000.00", rows[0].BaseAllowance);
        Assert.Equal("4000.00", rows[1].BaseAllowance);
    }

    [Fact]
    public void Rollover_does_not_count_unused_allowance_twice_and_resets_after_overspending_and_month_end()
    {
        var first = new DateOnly(2026, 4, 28);
        var setting = SpendingPlanRevision.Allowance(Owner, first, "manual", "NGN", 5000, true, 0);
        var expenses = new[] { new DailyRecordedExpense(first, "NGN", 3000),
            new DailyRecordedExpense(first.AddDays(1), "NGN", 6000), new DailyRecordedExpense(first.AddDays(2), "NGN", 7000) };
        var data = new PlanData([], [setting], expenses);
        var rows = AllowanceCalculator.Calculate(data, first, first.AddDays(3), "NGN");

        Assert.Equal(new[] { "0.00", "2000.00", "1000.00", "0.00" }, rows.Select(row => row.RolloverAmount));
        Assert.Equal(new[] { "2000.00", "1000.00", "-1000.00", "5000.00" }, rows.Select(row => row.Remaining));

        var corrected = data with { Spending = [] };
        Assert.Equal("10000.00", AllowanceCalculator.Calculate(corrected, first.AddDays(2), first.AddDays(2), "NGN")[0].RolloverAmount);
        Assert.Equal("0.00", AllowanceCalculator.Calculate(corrected, first.AddDays(3), first.AddDays(3), "NGN")[0].RolloverAmount);
    }

    [Fact]
    public void Monthly_cap_uses_opening_spend_and_keeps_other_currencies_separate()
    {
        var first = new DateOnly(2026, 4, 1);
        var budget = Plan(first, 100m);
        var data = new PlanData([budget],
            [SpendingPlanRevision.Budget(budget, first, 100m, 0),
                SpendingPlanRevision.Allowance(Owner, first, "manual", "NGN", 60m, true, 0)],
            [new(first, "NGN", 30m), new(first.AddDays(1), "NGN", 80m), new(first, "USD", 500)]);
        var rows = AllowanceCalculator.Calculate(data, first, first.AddDays(2), "USD");

        Assert.Equal("70.00", rows[1].DailyLimit);
        Assert.Equal("10.00", rows[1].RolloverAmount);
        Assert.Equal("-10.00", rows[1].Remaining);
        Assert.Equal("0.00", rows[2].DailyLimit);
        Assert.Null(rows[2].UsedPercent);
        Assert.Equal("500.00", AllowanceCalculator.Calculate(data, first, first, "NGN", "USD")[0].Spent);
        Assert.Null(AllowanceCalculator.Calculate(data, first, first, "NGN", "USD")[0].DailyLimit);
    }

    [Fact]
    public void Disabled_rollover_and_automatic_without_budget_return_correct_states()
    {
        var first = new DateOnly(2026, 5, 1);
        var data = new PlanData([], [SpendingPlanRevision.Allowance(Owner, first, "manual", "NGN", 5m, false, 0)], []);
        Assert.Equal("5.00", AllowanceCalculator.Calculate(data, first.AddDays(1), first.AddDays(1), "NGN")[0].DailyLimit);
        var automatic = data with { Revisions = [SpendingPlanRevision.Allowance(Owner, first, "automatic", "NGN", null, true, 0)] };
        Assert.Null(AllowanceCalculator.Calculate(automatic, first, first, "NGN")[0].DailyLimit);
        var none = data with { Revisions = [] };
        Assert.Equal("none", AllowanceCalculator.Calculate(none, first, first, "CAD")[0].Mode);
    }

    private static MonthlyBudget Plan(DateOnly month, decimal amount) =>
        new(Owner, Guid.NewGuid(), month, "NGN", amount, DateTime.UtcNow);
}

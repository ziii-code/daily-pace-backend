using Pace.Application.Finances;
using Pace.Domain.Entities;

namespace Pace.Application.Budgets;

public static class AllowanceCalculator
{
    public static DateOnly MonthStart(DateOnly date) => new(date.Year, date.Month, 1);
    public static DateOnly MonthEnd(DateOnly date) =>
        new(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));

    public static SpendingPlanRevision? EffectiveSetting(IEnumerable<SpendingPlanRevision> revisions, DateOnly date) =>
        Latest(revisions.Where(row => row.BudgetId == null), date);

    public static SpendingPlanRevision? Latest(IEnumerable<SpendingPlanRevision> revisions, DateOnly date) =>
        revisions.Where(row => row.EffectiveOn <= date).OrderByDescending(row => row.EffectiveOn)
            .ThenByDescending(row => row.Id).FirstOrDefault();

    public static (MonthlyBudget? Budget, SpendingPlanRevision? Revision) ApplicableBudget(
        PlanData data, DateOnly date, string currency)
    {
        var month = MonthStart(date);
        MonthlyBudget? active = null;
        SpendingPlanRevision? revision = null;
        foreach (var budget in data.Budgets.Where(row => row.Month == month && row.Currency == currency &&
                     (row.ArchivedOn == null || row.ArchivedOn > date)))
        {
            var candidate = Latest(data.Revisions.Where(row => row.BudgetId == budget.Id), date);
            if (candidate is null || (revision is not null && (candidate.EffectiveOn, candidate.Id)
                    .CompareTo((revision.EffectiveOn, revision.Id)) <= 0))
                continue;

            active = budget;
            revision = candidate;
        }
        return (active, revision);
    }

    public static IReadOnlyList<AllowanceDay> Calculate(PlanData data, DateOnly from, DateOnly to, string preferred,
        string? currencyFilter = null)
    {
        var spending = data.Spending.ToDictionary(row => (row.Date, row.Currency), row => row.Amount);
        var spentBefore = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var result = new List<AllowanceDay>();
        DayCarry? previous = null;
        for (var date = MonthStart(from); ; date = date.AddDays(1))
        {
            if (date.Day == 1)
            {
                spentBefore.Clear();
                previous = null;
            }

            var choice = EffectiveSetting(data.Revisions, date);
            var currency = currencyFilter ?? choice?.Currency ?? preferred;
            var mode = choice?.Currency == currency ? choice.Mode ?? SpendingPlanRevision.None : SpendingPlanRevision.None;
            var (budget, revision) = mode == SpendingPlanRevision.None ? (null, null) : ApplicableBudget(data, date, currency);
            var balance = revision is null ? (decimal?)null : Math.Max(0, revision.Amount!.Value - spentBefore.GetValueOrDefault(currency));
            var anchor = mode == SpendingPlanRevision.Automatic && revision is not null
                ? Later(choice!, revision) : null;
            decimal? baseAmount = mode switch
            {
                SpendingPlanRevision.Manual => choice!.Amount,
                SpendingPlanRevision.Automatic when anchor is not null =>
                    DailyShare(revision!.Amount!.Value, anchor, date),
                _ => null
            };

            var rollover = baseAmount is not null && choice!.RolloverEnabled;
            var carry = rollover && previous is { Enabled: true } prior && prior.Currency == currency &&
                prior.BudgetId == budget?.Id && prior.AnchorId == anchor?.Id ? prior.Unused : 0m;
            var spent = spending.GetValueOrDefault((date, currency));
            var limit = baseAmount + carry;
            if (limit.HasValue && balance.HasValue)
                limit = Math.Min(limit.Value, balance.Value);
            var contribution = limit.HasValue ? Math.Max(0, limit.Value - baseAmount!.Value) : (decimal?)null;
            var remaining = limit - spent;
            if (date >= from)
                result.Add(new(date, currency, mode, Money(baseAmount), Money(contribution), Money(limit),
                    FinancialAmounts.Format(spent), Money(remaining), limit > 0 ? Percent(spent, limit.Value) : null,
                    choice?.Currency == currency && choice.RolloverEnabled));

            previous = new(currency, budget?.Id, anchor?.Id, rollover, Math.Max(0, remaining ?? 0));
            foreach (var row in data.Spending.Where(item => item.Date == date))
                spentBefore[row.Currency] = spentBefore.GetValueOrDefault(row.Currency) + row.Amount;

            if (date == to)
                return result;
        }
    }

    public static decimal Percent(decimal amount, decimal total) =>
        decimal.Round(amount / total * 100m, 2, MidpointRounding.AwayFromZero);

    private static SpendingPlanRevision Later(SpendingPlanRevision first, SpendingPlanRevision second) =>
        (first.EffectiveOn, first.Id).CompareTo((second.EffectiveOn, second.Id)) >= 0 ? first : second;

    private static decimal DailyShare(decimal monthlyAmount, SpendingPlanRevision anchor, DateOnly date)
    {
        var month = MonthStart(date);
        var start = anchor.EffectiveOn > month ? anchor.EffectiveOn : month;
        var available = Math.Max(0, monthlyAmount - (anchor.MonthAtChange == month ? anchor.SpentAtChange : 0m));
        var days = MonthEnd(date).DayNumber - start.DayNumber + 1;
        var cents = available * 100m;
        var each = decimal.Floor(cents / days);
        var remainder = cents - each * days;
        return (each + (date.DayNumber - start.DayNumber < remainder ? 1 : 0)) / 100m;
    }

    private static string? Money(decimal? value) => value.HasValue ? FinancialAmounts.Format(value.Value) : null;

    private sealed record DayCarry(string Currency, Guid? BudgetId, long? AnchorId, bool Enabled, decimal Unused);
}

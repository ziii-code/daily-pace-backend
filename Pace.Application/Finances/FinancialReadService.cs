using Pace.Application.Accounts;
using Pace.Application.Calendar;
using Pace.Domain.Entities;

namespace Pace.Application.Finances;

public sealed class FinancialReadService(ICurrentUser current, IFinancialQueries queries, UserCalendar calendar)
{
    public const int DayRangeLimit = 366;
    public const int ExtendedRangeLimit = 731;

    public Task<FinancialRead<FinancialSummary>> SummaryAsync(FinanceQuery query, CancellationToken token) =>
        ReadAsync(query, ExtendedRangeLimit, async (owner, range) =>
        {
            var totals = await queries.TotalsAsync(owner, range, token);
            var selected = totals.Where(row => row.Currency == range.Currency).ToArray();
            var income = selected.SingleOrDefault(row => row.Type == FinancialCategory.Income);
            var expense = selected.SingleOrDefault(row => row.Type == FinancialCategory.Expense);
            var received = income?.Amount ?? 0;
            var spent = expense?.Amount ?? 0;
            return new FinancialSummary(range.From, range.To, range.Currency, range.Timezone,
                FinancialAmounts.Format(received), FinancialAmounts.Format(spent), FinancialAmounts.Format(received - spent),
                income?.Count ?? 0, expense?.Count ?? 0, totals.Any(row => row.Currency != range.Currency));
        }, token);

    public Task<FinancialRead<CategoryFinancialSummary>> CategoriesAsync(CategoryFinanceQuery query, CancellationToken token) =>
        ReadAsync(new(query.From, query.To, query.Currency), ExtendedRangeLimit, async (owner, range) =>
        {
            var type = query.Type ?? FinancialCategory.Expense;
            var rows = await queries.CategoryTotalsAsync(owner, range, type, token);
            var total = rows.Sum(row => row.Amount);
            return new CategoryFinancialSummary(range.Currency, type, FinancialAmounts.Format(total), rows.Select(row =>
                new CategoryFinancialItem(row.Category.Id, row.Category.Name, row.Category.Icon, row.Category.Color,
                    row.Category.IsArchived, FinancialAmounts.Format(row.Amount),
                    total == 0 ? 0 : decimal.Round(row.Amount / total * 100m, 2, MidpointRounding.AwayFromZero),
                    row.Count)).ToArray());
        }, token);

    public Task<FinancialRead<FinancialTrends>> TrendsAsync(TrendQuery query, CancellationToken token)
    {
        var interval = query.Interval ?? "day";
        return ReadAsync(new(query.From, query.To, query.Currency),
            interval == "day" ? DayRangeLimit : ExtendedRangeLimit, async (owner, range) =>
            {
                var rows = await queries.DateTotalsAsync(owner, range, token);
                var grouped = rows.ToLookup(row => interval == "day" ? row.Date : MonthStart(row.Date));
                var items = new List<FinancialPeriod>();
                for (var period = range.From; ; )
                {
                    var key = interval == "day" ? period : MonthStart(period);
                    var end = interval == "day" ? period :
                        new DateOnly(period.Year, period.Month, DateTime.DaysInMonth(period.Year, period.Month));
                    if (end > range.To)
                        end = range.To;
                    var income = grouped[key].Where(row => row.Type == FinancialCategory.Income).Sum(row => row.Amount);
                    var expenses = grouped[key].Where(row => row.Type == FinancialCategory.Expense).Sum(row => row.Amount);
                    items.Add(new(period, end, FinancialAmounts.Format(income), FinancialAmounts.Format(expenses),
                        FinancialAmounts.Format(income - expenses)));
                    if (end == range.To)
                        break;
                    period = end.AddDays(1);
                }

                return new FinancialTrends(range.From, range.To, range.Currency, range.Timezone, interval, items);
            }, token);
    }

    private Task<FinancialRead<T>> ReadAsync<T>(FinanceQuery query, int maximumDays,
        Func<Guid, FinancialDateRange, Task<T>> read, CancellationToken token) where T : class
    {
        if (current.UserId is not { } owner || current.SessionId is null)
            return Task.FromResult(new FinancialRead<T>(null));

        return queries.WithSnapshotAsync(owner, async (preferred, timezone) =>
        {
            var today = calendar.CurrentLocalDate(timezone);
            var from = query.From ?? MonthStart(today);
            var to = query.To ?? today;
            if (from < TransactionRules.EarliestDate || from > to || to.DayNumber - from.DayNumber + 1 > maximumDays)
                return new FinancialRead<T>(null, $"Use an inclusive date range of 1 to {maximumDays} days, starting in year 1000 or later.");

            return new FinancialRead<T>(await read(owner, new(from, to, query.Currency ?? preferred, timezone)));
        }, token);
    }

    private static DateOnly MonthStart(DateOnly date) => new(date.Year, date.Month, 1);
}

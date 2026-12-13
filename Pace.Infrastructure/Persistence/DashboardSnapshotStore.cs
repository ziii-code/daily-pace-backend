using System.Data;
using Microsoft.EntityFrameworkCore;
using Pace.Application.Accounts;
using Pace.Application.Budgets;
using Pace.Application.Calendar;
using Pace.Application.Dashboard;
using Pace.Application.Finances;
using Pace.Domain.Preferences;

namespace Pace.Infrastructure.Persistence;

internal sealed class DashboardSnapshotStore(PaceDbContext database, ISessionStore sessions, UserCalendar calendar,
    IIncomeSourceQueries sources, ISpendingPlanStore plans)
    : IDashboardSnapshotStore
{
    public async Task<DashboardSnapshot?> ReadAsync(Guid userId, Guid sessionId, DateTimeOffset asOf,
        CancellationToken cancellationToken, Guid? incomeSourceId = null)
    {
        // InnoDB uses the first consistent read for the snapshot. The session, preferences,
        // totals and recent expenses all read that same committed version.
        await using var transaction = await database.Database.BeginTransactionAsync(
            IsolationLevel.RepeatableRead, cancellationToken);

        if (await sessions.FindEligibleProfileAsync(userId, sessionId, asOf.UtcDateTime, cancellationToken) is null)
            return null;

        var preferences = await database.UserPreferences.AsNoTracking().Where(value => value.UserId == userId)
            .Select(value => new { value.Currency, value.Timezone }).SingleOrDefaultAsync(cancellationToken);
        var currency = preferences?.Currency ?? RegionalPreferences.DefaultCurrency;
        var timezone = preferences?.Timezone ?? RegionalPreferences.DefaultTimezone;
        var today = calendar.LocalDateAt(asOf, timezone);
        var start = today.AddDays(-6);
        var scoreStart = today.AddDays(-28);
        var previousMonth = AllowanceCalculator.MonthStart(today).AddMonths(-1);
        var plan = await plans.RangeAsync(userId, previousMonth < scoreStart ? previousMonth : scoreStart, today,
            cancellationToken);
        var todayAllowance = AllowanceCalculator.Calculate(plan, today, today, currency)[0];
        if (todayAllowance.DailyLimit is not null)
            currency = todayAllowance.Currency;
        var allowances = AllowanceCalculator.Calculate(plan, start, today, currency);

        var visible = database.Expenses.AsNoTracking()
            .Where(expense => expense.UserId == userId && expense.DeletedAt == null);

        var daily = await visible
            .Where(expense => expense.ExpenseDate >= start && expense.ExpenseDate <= today && expense.Currency == currency)
            .GroupBy(expense => expense.ExpenseDate)
            .Select(group => new DashboardDaySpending(group.Key, group.Sum(expense => expense.Amount)))
            .ToListAsync(cancellationToken);
        var otherCurrencies = await visible.AnyAsync(
            expense => expense.ExpenseDate == today && expense.Currency != currency, cancellationToken);

        var recent = await (from expense in visible.TagWith("Dashboard recent expenses")
                            join category in database.FinancialCategories.AsNoTracking() on expense.CategoryId equals category.Id
                            orderby expense.ExpenseDate descending, expense.CreatedAt descending, expense.Id descending
                            select new DashboardExpense(expense.Id, expense.ExpenseDate, expense.CreatedAt, expense.Amount,
                                expense.Currency, expense.Description,
                                new DashboardCategory(category.Id, category.Name, category.Icon, category.Color, category.IsArchived),
                                expense.IncomeSourceId))
            .Take(4).ToListAsync(cancellationToken);

        var selected = incomeSourceId is { } id ? await sources.FindAsync(userId, id, cancellationToken) : null;
        var tracked = await FinancialActivityStore.TrackedDatesAsync(database, userId, today, cancellationToken);
        var createdAt = await database.Users.Where(row => row.Id == userId).Select(row => row.CreatedAt)
            .SingleAsync(cancellationToken);
        var accountDate = calendar.LocalDateAt(new DateTimeOffset(DateTime.SpecifyKind(createdAt, DateTimeKind.Utc)), timezone);
        var streak = FinancialProgress.Streak(tracked, today);
        var score = FinancialProgress.Score(plan, tracked, today, accountDate, currency);
        await transaction.CommitAsync(cancellationToken);
        return new(asOf, today, timezone, currency, daily, otherCurrencies, recent, selected, allowances, streak, score);
    }
}

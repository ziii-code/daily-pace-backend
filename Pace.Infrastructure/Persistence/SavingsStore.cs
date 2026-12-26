using Microsoft.EntityFrameworkCore;
using Pace.Application.Finances;
using Pace.Application.Savings;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

internal sealed class SavingsStore(PaceDbContext db) : ISavingsStore
{
    public Task<SavingsPlan?> FindPlanAsync(Guid owner, Guid id, CancellationToken token) =>
        db.SavingsPlans.SingleOrDefaultAsync(row => row.UserId == owner && row.Id == id, token);

    public Task<SavingsPlan?> FindPlanSubmissionAsync(Guid owner, Guid submission, CancellationToken token) =>
        db.SavingsPlans.SingleOrDefaultAsync(row => row.UserId == owner && row.ClientSubmissionId == submission, token);

    public Task<SavingsContribution?> FindContributionSubmissionAsync(Guid owner, Guid submission, CancellationToken token) =>
        db.SavingsContributions.AsNoTracking().SingleOrDefaultAsync(
            row => row.UserId == owner && row.ClientSubmissionId == submission, token);

    public async Task<SavingsTotals> TotalsAsync(Guid owner, Guid plan, CancellationToken token) =>
        await Contributions(owner, plan).GroupBy(row => row.PlanId)
            .Select(group => new SavingsTotals(group.Sum(row => row.Amount), group.LongCount(), group.Max(row => row.ContributionDate)))
            .SingleOrDefaultAsync(token) ?? new(0m, 0, null);

    public async Task<IReadOnlyList<SavingsDateTotal>> DayTotalsAsync(Guid owner, Guid plan, DateOnly from, DateOnly to,
        CancellationToken token) =>
        await Contributions(owner, plan).Where(row => row.ContributionDate >= from && row.ContributionDate <= to)
            .GroupBy(row => row.ContributionDate)
            .Select(group => new SavingsDateTotal(group.Key, group.Sum(row => row.Amount), group.LongCount())).ToListAsync(token);

    public async Task<FinancialPage<SavingsPlanRow>> ListAsync(Guid owner, SavingsPlanQuery query, DateOnly today, CancellationToken token)
    {
        var plans = db.SavingsPlans.AsNoTracking().Where(row => row.UserId == owner);
        if (query.Type is { } type)
            plans = plans.Where(row => row.Type == type);
        if (query.Currency is { } currency)
            plans = plans.Where(row => row.Currency == currency);
        plans = query.Status switch
        {
            "upcoming" => plans.Where(row => row.CompletedOn == null && row.StartDate > today),
            "active" => plans.Where(row => row.CompletedOn == null && row.StartDate <= today &&
                (row.TargetAmount == null || row.TargetDate == null || row.TargetDate >= today)),
            "overdue" => plans.Where(row => row.CompletedOn == null && row.TargetAmount != null && row.TargetDate < today),
            "completed" => plans.Where(row => row.CompletedOn != null && (row.TargetDate == null || row.CompletedOn <= row.TargetDate)),
            "completed_late" => plans.Where(row => row.CompletedOn != null && row.CompletedOn > row.TargetDate),
            _ => plans
        };
        var count = await plans.LongCountAsync(token);
        var page = await plans.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(token);
        var ids = page.Select(row => row.Id).ToArray();
        if (ids.Length == 0)
            return new([], query.Page, query.PageSize, count);
        var totals = await db.SavingsContributions.AsNoTracking()
            .Where(row => row.UserId == owner && ids.Contains(row.PlanId))
            .GroupBy(row => row.PlanId).Select(group => new
            {
                Id = group.Key, Amount = group.Sum(row => row.Amount), Count = group.LongCount(), Date = group.Max(row => row.ContributionDate)
            }).ToDictionaryAsync(row => row.Id, token);
        return new(page.Select(row => new SavingsPlanRow(row, totals.TryGetValue(row.Id, out var total)
            ? new(total.Amount, total.Count, total.Date) : new(0m, 0, null))).ToArray(), query.Page, query.PageSize, count);
    }

    public async Task<FinancialPage<SavingsContributionResponse>> HistoryAsync(Guid owner, Guid plan, SavingsHistoryQuery query,
        CancellationToken token)
    {
        var rows = Contributions(owner, plan);
        if (query.From is { } from)
            rows = rows.Where(row => row.ContributionDate >= from);
        if (query.To is { } to)
            rows = rows.Where(row => row.ContributionDate <= to);
        var count = await rows.LongCountAsync(token);
        var page = await rows.OrderByDescending(row => row.ContributionDate).ThenByDescending(row => row.CreatedAt)
            .ThenByDescending(row => row.Id).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(token);
        return new(page.Select(SavingsResponses.Contribution).ToArray(), query.Page, query.PageSize, count);
    }

    public async Task<SavingsOverview> SummaryAsync(Guid owner, string currency, DateOnly today, CancellationToken token)
    {
        var plans = db.SavingsPlans.Where(row => row.UserId == owner);
        var scoped = plans.Where(row => row.Currency == currency);
        var counts = await scoped.GroupBy(row => row.Currency).Select(group => new
        {
            Initial = group.Sum(row => row.InitialSavedAmount), Total = group.Count(),
            Active = group.Count(row => row.CompletedOn == null && row.StartDate <= today &&
                (row.TargetAmount == null || row.TargetDate == null || row.TargetDate >= today)),
            Upcoming = group.Count(row => row.CompletedOn == null && row.StartDate > today),
            Overdue = group.Count(row => row.CompletedOn == null && row.TargetAmount != null && row.TargetDate < today),
            Completed = group.Count(row => row.CompletedOn != null)
        }).SingleOrDefaultAsync(token);
        var contributed = counts is null ? 0m : await (from contribution in db.SavingsContributions
            join plan in scoped on contribution.PlanId equals plan.Id
            where contribution.UserId == owner
            select (decimal?)contribution.Amount).SumAsync(token) ?? 0m;
        var initial = counts?.Initial ?? 0m;
        return new(currency, FinancialAmounts.Format(initial + contributed), FinancialAmounts.Format(initial),
            FinancialAmounts.Format(contributed), counts?.Total ?? 0, counts?.Active ?? 0, counts?.Upcoming ?? 0,
            counts?.Overdue ?? 0, counts?.Completed ?? 0, await plans.AnyAsync(row => row.Currency != currency, token));
    }

    public async Task<bool> RemindersAllowedAsync(Guid owner, CancellationToken token) =>
        await db.UserPreferences.Where(row => row.UserId == owner)
            .Where(row => row.NotificationsEnabled && row.SavingsGoalReminder)
            .Select(row => new { row.Schedule }).SingleOrDefaultAsync(token) is { } prefs &&
            (prefs.Schedule?.SavingsContributionReminder ?? true);

    public async Task PlanChangedAsync(SavingsPlan plan, (decimal Previous, decimal Saved)? progress, DateOnly today,
        DateTimeOffset now, CancellationToken token)
    {
        var prefs = await db.UserPreferences.FindAsync([plan.UserId], token);
        if (prefs is not { NotificationsEnabled: true, SavingsGoalReminder: true })
            return;

        prefs.RequestFinancialCheck();
        if (plan.TargetAmount is not { } target || progress is not (var previous, var saved) || saved <= previous)
            return;

        var schedule = prefs.Schedule ?? new();
        // Contributions are append-only and serialized by the account lock. Only emit crossings.
        foreach (var percent in new[] { 25, 50, 75, 100 })
        {
            var threshold = target * percent / 100m;
            if (previous >= threshold || saved < threshold ||
                !(percent == 100 ? schedule.SavingsCompletion : schedule.SavingsMilestones))
                continue;

            var kind = percent == 100 ? "savings_completed" : "savings_milestone";
            var key = FormattableString.Invariant($"sm:{plan.Id:N}:{percent}");
            db.FinancialNotifications.Add(new(Guid.NewGuid(), plan.UserId, kind, key, today, plan.Currency,
                percent, now.UtcDateTime) { SavingsPlanId = plan.Id });
        }
    }

    public void Add(SavingsPlan plan) => db.SavingsPlans.Add(plan);
    public void Add(SavingsContribution contribution) => db.SavingsContributions.Add(contribution);

    private IQueryable<SavingsContribution> Contributions(Guid owner, Guid plan) =>
        db.SavingsContributions.AsNoTracking().Where(row => row.UserId == owner && row.PlanId == plan);
}

using System.Globalization;
using Pace.Application.Accounts;
using Pace.Application.Calendar;
using Pace.Application.Dashboard;
using Pace.Application.Finances;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Application.Budgets;

public sealed class SpendingPlanService(ICurrentUser current, ISessionStore sessions, ISpendingPlanStore store,
    UserCalendar calendar, TimeProvider clock, IFundingStore funding,
    IFinancialNotificationEvaluator notifications)
{
    public const int MaxHistoryDays = 93;

    public static bool TryMonth(string? month, out DateOnly value) =>
        DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out value) && value >= TransactionRules.EarliestDate;

    public Task<PlanResult<BudgetPage>> ListAsync(BudgetQuery query, DateOnly? month, CancellationToken token) =>
        ReadAsync(async (owner, today, _) =>
        {
            var page = await store.ListBudgetsAsync(owner, month, query, token);
            var ids = page.Items.Select(row => row.Id).ToArray();
            var revisions = await store.RevisionsAsync(owner, DateOnly.MaxValue, ids, token);
            var spent = await store.SpendingAsync(owner, page.Items.Select(row => row.Month).Distinct().ToArray(), token);
            var totals = spent.GroupBy(row => (AllowanceCalculator.MonthStart(row.Date), row.Currency))
                .ToDictionary(group => group.Key, group => group.Sum(row => row.Amount));
            var items = new List<BudgetResponse>(page.Items.Count);
            foreach (var row in page.Items)
                items.Add(await DescribeBudgetAsync(row, revisions, today,
                    totals.GetValueOrDefault((row.Month, row.Currency)), token));
            return new PlanResult<BudgetPage>(PlanStatus.Ok, new(items, query.Page, query.PageSize, page.Count));
        }, token);

    public Task<PlanResult<BudgetResponse>> GetAsync(Guid id, CancellationToken token) =>
        ReadAsync(async (owner, today, _) =>
        {
            var budget = await store.FindBudgetAsync(owner, id, token);
            return budget is null ? new(PlanStatus.Missing) : await BudgetResultAsync(budget, today, PlanStatus.Ok, token);
        }, token);

    public Task<PlanResult<BudgetResponse>> CreateAsync(CreateBudgetRequest request, DateOnly month, CancellationToken token) =>
        WriteAsync<BudgetResponse>(async (owner, now, today) =>
        {
            var prior = await store.FindSubmissionAsync(owner, request.ClientSubmissionId, token);
            if (prior is not null)
            {
                return prior.ArchivedOn is not null ||
                    (prior.Month, prior.Currency, prior.SubmissionAmount, prior.Name, FundingRules.SourceOf(prior)) !=
                    (month, request.Currency, request.Amount, request.Name, request.FundingSource)
                    ? new(PlanStatus.Conflict) : await BudgetResultAsync(prior, today, PlanStatus.Ok, token);
            }

            if (month < AllowanceCalculator.MonthStart(today))
                return new(PlanStatus.InvalidMonth);
            if (await store.HasUnarchivedBudgetAsync(owner, month, request.Currency, token))
                return new(PlanStatus.Conflict);

            var effective = month > today ? month : today;
            if (month <= today)
            {
                var existing = await store.RangeAsync(owner, today, today, token);
                var settings = AllowanceCalculator.EffectiveSetting(existing.Revisions, today);
                if (settings?.Currency == request.Currency ||
                    existing.Budgets.Any(row => row.Currency == request.Currency))
                    effective = today.AddDays(1);
                if (AllowanceCalculator.MonthStart(effective) != month)
                    return new(PlanStatus.InvalidMonth);
            }

            if (request.FundingSource is { } source)
            {
                var position = await funding.PositionAsync(owner, source, today, token);
                if (position is null || position.Archived || position.Currency != request.Currency ||
                    position.EffectiveOn > effective || request.Amount > position.Unallocated)
                    return new(PlanStatus.FundingUnavailable);
            }
            var budget = new MonthlyBudget(owner, request.ClientSubmissionId, month, request.Currency, request.Amount, now,
                request.Name, request.FundingSource is { Kind: "income" } income ? income.Id : null,
                request.FundingSource is { Kind: "openingFunds" } opening ? opening.Id : null);
            var spent = budget.IsFunded ? 0 : await MonthSpentAsync(owner, month, request.Currency, token);
            store.Add(budget);
            store.Add(SpendingPlanRevision.Budget(budget, effective, request.Amount, spent));
            await store.SaveAsync(token);
            return await BudgetResultAsync(budget, today, PlanStatus.Created, token);
        }, token);

    public Task<PlanResult<BudgetResponse>> UpdateAsync(Guid id, decimal amount, CancellationToken token) =>
        WriteAsync<BudgetResponse>(async (owner, now, today) =>
        {
            var budget = await store.FindBudgetAsync(owner, id, token);
            if (budget is null)
                return new(PlanStatus.Missing);
            if (budget.ArchivedOn.HasValue || budget.Month < AllowanceCalculator.MonthStart(today))
                return new(PlanStatus.Conflict);

            var effective = budget.Month > today ? budget.Month : today.AddDays(1);
            if (AllowanceCalculator.MonthStart(effective) != budget.Month)
                return new(PlanStatus.InvalidMonth);

            var revisions = await store.RevisionsAsync(owner, DateOnly.MaxValue, [budget.Id], token);
            var last = AllowanceCalculator.Latest(revisions, DateOnly.MaxValue)!;
            if (last.EffectiveOn > effective)
                effective = last.EffectiveOn;
            if (AllowanceCalculator.Latest(revisions, effective)?.Amount != amount)
            {
                var spent = await MonthSpentAsync(owner, budget.Month, budget.Currency, token);
                if (FundingRules.SourceOf(budget) is { } source)
                {
                    spent = await funding.BudgetSpentAsync(owner, budget.Id, today, token);
                    var currentReservation = FundingRules.Reservation(budget, revisions, today, spent);
                    var replacement = FundingRules.Reservation(budget, revisions, today, spent, amount);
                    var position = await funding.PositionAsync(owner, source, today, token);
                    if (position is null || position.Archived || (replacement > currentReservation &&
                        replacement - currentReservation > position.Unallocated))
                        return new(PlanStatus.FundingUnavailable);
                }
                store.Add(SpendingPlanRevision.Budget(budget, effective, amount, spent));
                budget.Touch(now);
                await store.SaveAsync(token);
            }
            return await BudgetResultAsync(budget, today, PlanStatus.Ok, token);
        }, token);

    public Task<PlanResult<BudgetResponse>> ArchiveAsync(Guid id, CancellationToken token) =>
        WriteAsync<BudgetResponse>(async (owner, now, today) =>
        {
            var budget = await store.FindBudgetAsync(owner, id, token);
            if (budget is null)
                return new(PlanStatus.Missing);
            if (budget.ArchivedOn.HasValue)
                return new(PlanStatus.Ok);
            if (budget.Month < AllowanceCalculator.MonthStart(today))
                return new(PlanStatus.Conflict);

            var effective = budget.Month > today ? budget.Month : today.AddDays(1);
            budget.Archive(effective, now);
            return new(PlanStatus.Ok);
        }, token);

    public Task<PlanResult<AllowanceSettingsResponse>> SettingsAsync(CancellationToken token) =>
        ReadAsync(async (owner, today, _) =>
            new PlanResult<AllowanceSettingsResponse>(PlanStatus.Ok, await SettingsOutputAsync(owner, today, token)), token);

    public Task<PlanResult<AllowanceSettingsResponse>> SetAllowanceAsync(SetAllowanceRequest request, CancellationToken token) =>
        WriteAsync<AllowanceSettingsResponse>(async (owner, _, today) =>
        {
            if (!ValidSettings(request))
                return new(PlanStatus.InvalidSettings);
            var settings = await store.SettingsAsync(owner, today, token);
            var last = settings.Pending ?? settings.Current;
            if (last is not null && (last.Mode, last.Currency, last.Amount, last.RolloverEnabled) ==
                (request.Mode, request.Currency, request.DailyAmount, request.RolloverEnabled))
                return new(PlanStatus.Ok, await SettingsOutputAsync(owner, today, token));

            var effective = last is null ? today : today.AddDays(1);
            if (last?.EffectiveOn > effective)
                effective = last.EffectiveOn;
            var spent = 0m;
            if (request.Mode == SpendingPlanRevision.Automatic)
            {
                var data = await store.RangeAsync(owner, effective, effective, token);
                var (budget, revision) = AllowanceCalculator.ApplicableBudget(data, effective, request.Currency!);
                if (revision is null)
                    return new(PlanStatus.Unavailable);
                spent = budget!.IsFunded ? await funding.BudgetSpentAsync(owner, budget.Id, today, token) :
                    await MonthSpentAsync(owner, AllowanceCalculator.MonthStart(effective), request.Currency!, token);
            }
            store.Add(SpendingPlanRevision.Allowance(owner, effective, request.Mode, request.Currency,
                request.DailyAmount, request.RolloverEnabled, spent));
            await store.SaveAsync(token);
            return new(PlanStatus.Ok, await SettingsOutputAsync(owner, today, token));
        }, token);

    public Task<PlanResult<AllowanceDay>> TodayAsync(CancellationToken token) =>
        ReadAsync(async (owner, today, preferred) =>
        {
            var data = await store.RangeAsync(owner, today, today, token);
            return new PlanResult<AllowanceDay>(PlanStatus.Ok, AllowanceCalculator.Calculate(data, today, today, preferred)[0]);
        }, token);

    public Task<PlanResult<AllowanceHistory>> HistoryAsync(DateOnly? from, DateOnly? to, string? currency, CancellationToken token) =>
        ReadAsync(async (owner, today, preferred) =>
        {
            var end = to ?? today;
            var start = from ?? AllowanceCalculator.MonthStart(end);
            if (start < TransactionRules.EarliestDate || end > today || start > end ||
                end.DayNumber - start.DayNumber + 1 > MaxHistoryDays)
                return new PlanResult<AllowanceHistory>(PlanStatus.InvalidMonth);

            var data = await store.RangeAsync(owner, start, end, token);
            return new PlanResult<AllowanceHistory>(PlanStatus.Ok, new(AllowanceCalculator.Calculate(data, start, end, preferred, currency)));
        }, token);

    private async Task<AllowanceSettingsResponse> SettingsOutputAsync(Guid owner, DateOnly today, CancellationToken token)
    {
        var (current, pending) = await store.SettingsAsync(owner, today, token);
        return new(Configuration(current), pending is not null ? Configuration(pending) : null);
    }

    private static AllowanceConfiguration Configuration(SpendingPlanRevision? row) =>
        new(row?.Mode ?? SpendingPlanRevision.None, row?.Currency,
            row?.Amount is { } amount ? FinancialAmounts.Format(amount) : null, row?.RolloverEnabled ?? false, row?.EffectiveOn);

    private async Task<PlanResult<BudgetResponse>> BudgetResultAsync(MonthlyBudget budget, DateOnly today, PlanStatus status,
        CancellationToken token)
    {
        var revisions = await store.RevisionsAsync(budget.UserId, DateOnly.MaxValue, [budget.Id], token);
        var spent = await MonthSpentAsync(budget.UserId, budget.Month, budget.Currency, token);
        return new(status, await DescribeBudgetAsync(budget, revisions, today, spent, token));
    }

    public async Task<BudgetResponse> DescribeBudgetAsync(MonthlyBudget budget, IEnumerable<SpendingPlanRevision> revisions,
        DateOnly today, decimal spent, CancellationToken token)
    {
        var records = revisions.Where(row => row.BudgetId == budget.Id).ToArray();
        var active = AllowanceCalculator.Latest(records, budget is { IsFunded: true, ArchivedOn: { } archived } && archived <= today
            ? archived.AddDays(-1) : today);
        var earliestDay = records.Min(row => row.EffectiveOn);
        var shown = active ?? AllowanceCalculator.Latest(records, earliestDay)!;
        var pending = AllowanceCalculator.Latest(records, DateOnly.MaxValue)!;
        var state = budget.ArchivedOn.HasValue ? "archived" : budget.Month < AllowanceCalculator.MonthStart(today)
            ? "completed" : active is null ? "planned" : "active";
        var amount = shown.Amount!.Value;
        FundingBalance? balance = null;
        string? reserved = null;
        if (FundingRules.SourceOf(budget) is { } source)
        {
            spent = await funding.BudgetSpentAsync(budget.UserId, budget.Id, today, token);
            balance = (await funding.PositionAsync(budget.UserId, source, today, token))?.Describe();
            reserved = FinancialAmounts.Format(FundingRules.Reservation(budget, records, today, spent));
        }
        return new(budget.Id, budget.Month.ToString("yyyy-MM", CultureInfo.InvariantCulture), budget.Currency,
            FinancialAmounts.Format(amount), FinancialAmounts.Format(spent), FinancialAmounts.Format(amount - spent),
            AllowanceCalculator.Percent(spent, amount), state, DateTime.SpecifyKind(budget.CreatedAt, DateTimeKind.Utc),
            DateTime.SpecifyKind(budget.UpdatedAt, DateTimeKind.Utc), shown.EffectiveOn,
            active is not null && pending.EffectiveOn > today && !budget.ArchivedOn.HasValue
                ? new(FinancialAmounts.Format(pending.Amount!.Value), pending.EffectiveOn) : null, budget.ArchivedOn,
            budget.Name, budget.IsFunded ? "funded" : "legacy", balance, reserved);
    }

    private async Task<decimal> MonthSpentAsync(Guid owner, DateOnly month, string currency, CancellationToken token) =>
        (await store.SpendingAsync(owner, [month], token)).Where(row => row.Currency == currency).Sum(row => row.Amount);

    private static bool ValidSettings(SetAllowanceRequest request) => request.Mode switch
    {
        SpendingPlanRevision.None => request.Currency is null && request.DailyAmount is null && !request.RolloverEnabled,
        SpendingPlanRevision.Automatic => RegionalPreferences.IsSupportedCurrency(request.Currency) && request.DailyAmount is null,
        SpendingPlanRevision.Manual => RegionalPreferences.IsSupportedCurrency(request.Currency) &&
            request.DailyAmount is { } amount && TransactionRules.IsValidAmount(amount),
        _ => false
    };

    private Task<PlanResult<T>> ReadAsync<T>(Func<Guid, DateOnly, string, Task<PlanResult<T>>> action,
        CancellationToken token) where T : class
    {
        if (current.UserId is not { } owner || current.SessionId is not { } session)
            return Task.FromResult(new PlanResult<T>(PlanStatus.Unauthorized));

        return store.InSnapshotAsync(async () =>
        {
            var now = clock.GetUtcNow();
            if (await sessions.FindEligibleProfileAsync(owner, session, now.UtcDateTime, token) is null)
                return new(PlanStatus.Unauthorized);
            var (currency, timezone) = await store.PreferencesAsync(owner, token);
            return await action(owner, calendar.LocalDateAt(now, timezone), currency);
        }, token);
    }

    private async Task<PlanResult<T>> WriteAsync<T>(Func<Guid, DateTime, DateOnly, Task<PlanResult<T>>> action,
        CancellationToken token) where T : class
    {
        if (current.UserId is not { } owner || current.SessionId is not { } session)
            return new(PlanStatus.Unauthorized);

        return await sessions.WithAccountLockAsync<PlanResult<T>>(owner, async _ =>
        {
            var now = clock.GetUtcNow();
            if (await sessions.FindEligibleProfileAsync(owner, session, now.UtcDateTime, token) is null)
                return new(PlanStatus.Unauthorized);
            var (_, timezone) = await store.PreferencesAsync(owner, token);
            var result = await action(owner, now.UtcDateTime, calendar.LocalDateAt(now, timezone));
            if (result.Status is PlanStatus.Ok or PlanStatus.Created)
                await notifications.EvaluateAsync(owner, now, token);
            return result;
        }, token) ?? new(PlanStatus.Unauthorized);
    }
}

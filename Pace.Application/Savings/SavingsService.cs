using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Pace.Application.Accounts;
using Pace.Application.Budgets;
using Pace.Application.Calendar;
using Pace.Application.Finances;
using Pace.Domain.Entities;
using Pace.Domain.Preferences;

namespace Pace.Application.Savings;

public sealed class SavingsService(ISavingsStore store, ISpendingPlanStore snapshots, ISessionStore sessions,
    ICurrentUser current, UserCalendar calendar, TimeProvider clock)
{
    public const int CalendarMaxDays = 93;
    private static readonly DateOnly LatestDate = new(9998, 12, 31);
    private static readonly TimeOnly DefaultReminder = new(19, 0);

    public Task<SavingsResult<SavingsPlanResponse>> CreatePlanAsync(CreateSavingsPlanRequest request, CancellationToken token) =>
        WriteAsync<SavingsPlanResponse>(async scope =>
        {
            var name = request.Name?.Trim();
            var initial = request.InitialSavedAmount ?? 0m;
            if (request.ClientSubmissionId == Guid.Empty || name is not { Length: > 0 and <= SavingsPlan.NameMaxLength } ||
                !RegionalPreferences.IsSupportedCurrency(request.Currency) ||
                request.Type is not (SavingsPlan.TargetBased or SavingsPlan.General) ||
                request.Frequency is not (SavingsPlan.Daily or SavingsPlan.Weekly or SavingsPlan.Monthly or SavingsPlan.Flexible) ||
                !IsDate(request.StartDate) || (request.TargetDate is { } deadline && (!IsDate(deadline) || deadline < request.StartDate)) ||
                (request.Type == SavingsPlan.TargetBased && request.TargetAmount is null) ||
                !ValidOptionalAmount(request.TargetAmount) || !ValidOptionalAmount(request.ExpectedContributionAmount) ||
                (initial != 0 && !TransactionRules.IsValidAmount(initial)) || !TryReminder(request.ReminderTime, out var reminder))
                return Invalid<SavingsPlanResponse>("Supply a valid plan type, name, currency, schedule, dates and amounts.");

            var digest = Hash(new
            {
                request.Type, Name = name, request.Currency, request.StartDate, request.Frequency,
                TargetAmount = Format(request.TargetAmount), request.TargetDate, Expected = Format(request.ExpectedContributionAmount),
                Initial = FinancialAmounts.Format(initial), Reminder = reminder.ToString("HH:mm", CultureInfo.InvariantCulture)
            });
            var plan = await store.FindPlanSubmissionAsync(scope.Owner, request.ClientSubmissionId, token);
            if (plan is not null)
                return Matches(plan.SubmissionDigest, digest)
                    ? new(SavingsStatus.Ok, await DescribeAsync(plan, await store.TotalsAsync(scope.Owner, plan.Id, token), scope, token))
                    : Conflict<SavingsPlanResponse>("This submission identifies a different savings plan.");

            plan = new(scope.Owner, request.ClientSubmissionId, digest, request.Type, name, request.Currency,
                request.TargetAmount, request.TargetDate, request.ExpectedContributionAmount, request.StartDate,
                request.Frequency, initial, reminder, scope.Now.UtcDateTime);
            store.Add(plan);
            await store.PlanChangedAsync(plan, (0, initial), scope.Today, scope.Now, token);
            await snapshots.SaveAsync(token);
            return new(SavingsStatus.Created, await DescribeAsync(plan, new(0m, 0, null), scope, token));
        }, token);

    public Task<SavingsResult<SavingsPlanResponse>> DetailAsync(Guid id, CancellationToken token) =>
        ReadAsync<SavingsPlanResponse>(async scope =>
        {
            var plan = await store.FindPlanAsync(scope.Owner, id, token);
            return plan is null ? Missing<SavingsPlanResponse>() :
                new(SavingsStatus.Ok, await DescribeAsync(plan, await store.TotalsAsync(scope.Owner, id, token), scope, token));
        }, token);

    public Task<SavingsResult<FinancialPage<SavingsPlanResponse>>> ListAsync(SavingsPlanQuery query, CancellationToken token) =>
        ReadAsync<FinancialPage<SavingsPlanResponse>>(async scope =>
        {
            if (!ValidPage(query.Page, query.PageSize) ||
                (query.Currency is not null && !RegionalPreferences.IsSupportedCurrency(query.Currency)) ||
                query.Type is not (null or SavingsPlan.TargetBased or SavingsPlan.General) ||
                query.Status is not (null or "active" or "upcoming" or "overdue" or "completed" or "completed_late"))
                return Invalid<FinancialPage<SavingsPlanResponse>>("Supply valid filters and pagination.");
            var rows = await store.ListAsync(scope.Owner, query, scope.Today, token);
            var allowed = await store.RemindersAllowedAsync(scope.Owner, token);
            var items = new List<SavingsPlanResponse>(rows.Items.Count);
            foreach (var row in rows.Items)
                items.Add(await DescribeAsync(row.Plan, row.Totals, scope, token, allowed));
            return new(SavingsStatus.Ok, new(items, rows.Page, rows.PageSize, rows.TotalCount));
        }, token);

    public Task<SavingsResult<SavingsContributionResponse>> RecordAsync(Guid planId, CreateSavingsContributionRequest request,
        CancellationToken token) => WriteAsync<SavingsContributionResponse>(async scope =>
    {
        var plan = await store.FindPlanAsync(scope.Owner, planId, token);
        if (plan is null)
            return Missing<SavingsContributionResponse>();
        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        if (request.ClientSubmissionId == Guid.Empty || !TransactionRules.IsValidAmount(request.Amount) ||
            notes?.Length > TransactionRules.NotesMaxLength || !IsDate(request.ContributionDate))
            return Invalid<SavingsContributionResponse>("Supply a positive amount of up to two decimal places, a valid date and notes of up to 500 characters.");
        var digest = Hash(new { planId, Amount = FinancialAmounts.Format(request.Amount), request.ContributionDate, Notes = notes });
        var previous = await store.FindContributionSubmissionAsync(scope.Owner, request.ClientSubmissionId, token);
        if (previous is not null)
            return Matches(previous.SubmissionDigest, digest) ? new(SavingsStatus.Ok, SavingsResponses.Contribution(previous)) :
                Conflict<SavingsContributionResponse>("This submission identifies a different contribution.");
        if (request.ContributionDate < plan.StartDate || request.ContributionDate > scope.Today)
            return Invalid<SavingsContributionResponse>("Contribution dates must fall between the plan start and today in your time zone.");
        if (plan.CompletedOn.HasValue)
            return Conflict<SavingsContributionResponse>("The plan has reached its savings target.");

        var totals = await store.TotalsAsync(scope.Owner, plan.Id, token);
        var saved = plan.InitialSavedAmount + totals.Amount + request.Amount;
        if (saved > TransactionRules.MaxAmount)
            return Conflict<SavingsContributionResponse>("This contribution would exceed the maximum tracked amount for a plan.");
        var latest = totals.LatestDate is { } date && date > request.ContributionDate ? date : request.ContributionDate;
        plan.RecordCompletion(saved, latest);
        var contribution = new SavingsContribution(plan, request.ClientSubmissionId, digest, request.Amount,
            request.ContributionDate, notes, scope.Now.UtcDateTime);
        store.Add(contribution);
        await store.PlanChangedAsync(plan, (saved - request.Amount, saved), scope.Today, scope.Now, token);
        return new(SavingsStatus.Created, SavingsResponses.Contribution(contribution));
    }, token);

    public Task<SavingsResult<FinancialPage<SavingsContributionResponse>>> HistoryAsync(Guid id, SavingsHistoryQuery query,
        CancellationToken token) => ReadAsync<FinancialPage<SavingsContributionResponse>>(async scope =>
    {
        if (await store.FindPlanAsync(scope.Owner, id, token) is null)
            return Missing<FinancialPage<SavingsContributionResponse>>();
        if (!ValidPage(query.Page, query.PageSize) || !ValidRange(query.From, query.To))
            return Invalid<FinancialPage<SavingsContributionResponse>>("Supply valid inclusive dates and pagination.");
        return new(SavingsStatus.Ok, await store.HistoryAsync(scope.Owner, id, query, token));
    }, token);

    public Task<SavingsResult<SavingsCalendarResponse>> CalendarAsync(Guid id, DateOnly? from, DateOnly? to,
        CancellationToken token) => ReadAsync<SavingsCalendarResponse>(async scope =>
    {
        var plan = await store.FindPlanAsync(scope.Owner, id, token);
        if (plan is null)
            return Missing<SavingsCalendarResponse>();
        var start = from ?? new DateOnly(scope.Today.Year, scope.Today.Month, 1);
        var end = to ?? start.AddDays(DateTime.DaysInMonth(start.Year, start.Month) - start.Day);
        if (!ValidRange(start, end) || end.DayNumber - start.DayNumber + 1 > CalendarMaxDays)
            return Invalid<SavingsCalendarResponse>("Choose up to 93 inclusive local calendar dates.");
        var periods = new List<SavingsPeriod>();
        var days = Enumerable.Range(0, end.DayNumber - start.DayNumber + 1).Select(start.AddDays).ToArray();
        foreach (var day in days)
            if (SavingsSchedule.PeriodAt(plan, day) is { } period && (periods.Count == 0 || periods[^1] != period))
                periods.Add(period);

        var first = periods.Count > 0 && periods[0].Start < start ? periods[0].Start : start;
        var last = periods.Count > 0 && periods[^1].End > end ? periods[^1].End : end;
        var activity = await store.DayTotalsAsync(scope.Owner, plan.Id, first, last, token);
        var byDate = activity.ToDictionary(item => item.Date);
        return new(SavingsStatus.Ok, new(start, end, scope.Today, scope.Zone,
            days.Select(day => byDate.TryGetValue(day, out var total)
                ? new SavingsCalendarDay(day, FinancialAmounts.Format(total.Amount), total.Count, "recorded")
                : new SavingsCalendarDay(day, "0.00", 0, plan.Frequency != SavingsPlan.Flexible && day > scope.Today &&
                    SavingsSchedule.PeriodAt(plan, day) is not null ? "upcoming" : "neutral")).ToArray(),
            periods.Select(period => SavingsSchedule.Describe(plan, period, Sum(activity, period), scope.Today)).ToArray()));
    }, token);

    public Task<SavingsResult<SavingsOverview>> SummaryAsync(string? currency, CancellationToken token) =>
        ReadAsync<SavingsOverview>(async scope =>
        {
            var selected = currency ?? scope.Currency;
            if (!RegionalPreferences.IsSupportedCurrency(selected))
                return Invalid<SavingsOverview>("Choose a supported uppercase currency code.");
            return new(SavingsStatus.Ok, await store.SummaryAsync(scope.Owner, selected, scope.Today, token));
        }, token);

    public Task<SavingsResult<SavingsReminder>> ConfigureReminderAsync(Guid id, UpdateSavingsReminderRequest request,
        CancellationToken token) => WriteAsync<SavingsReminder>(async scope =>
    {
        var plan = await store.FindPlanAsync(scope.Owner, id, token);
        if (plan is null)
            return Missing<SavingsReminder>();
        if (request.ReminderTime is null || !TryReminder(request.ReminderTime, out var time))
            return Invalid<SavingsReminder>("Use local 24-hour time in HH:mm format.");
        plan.ConfigureReminder(time);
        await store.PlanChangedAsync(plan, null, scope.Today, scope.Now, token);
        return new(SavingsStatus.Ok, await ReminderAsync(plan, scope, await store.RemindersAllowedAsync(scope.Owner, token), token));
    }, token);

    private async Task<SavingsPlanResponse> DescribeAsync(SavingsPlan plan, SavingsTotals totals, Scope scope,
        CancellationToken token, bool? allowed = null) => SavingsResponses.Plan(plan, totals,
            await ReminderAsync(plan, scope, allowed ?? await store.RemindersAllowedAsync(scope.Owner, token), token), scope.Today);

    private async Task<SavingsReminder> ReminderAsync(SavingsPlan plan, Scope scope, bool allowed, CancellationToken token)
    {
        var currentPeriod = SavingsSchedule.PeriodAt(plan, scope.Today);
        var closedPeriod = SavingsSchedule.LastClosed(plan, scope.Today);
        IReadOnlyList<SavingsDateTotal> totals = [];
        if ((closedPeriod ?? currentPeriod) is { } first && (currentPeriod ?? closedPeriod) is { } last)
            totals = await store.DayTotalsAsync(scope.Owner, plan.Id, first.Start, last.End, token);

        SavingsPeriodResponse? Describe(SavingsPeriod? period) => period is { } range
            ? SavingsSchedule.Describe(plan, range, Sum(totals, range), scope.Today) : null;
        return SavingsResponses.Reminder(plan, scope.Today, scope.Now, scope.Zone, allowed, calendar,
            Describe(currentPeriod), Describe(closedPeriod));
    }

    private async Task<SavingsResult<T>> ReadAsync<T>(Func<Scope, Task<SavingsResult<T>>> action, CancellationToken token)
        where T : class
    {
        if (current.UserId is not { } owner || current.SessionId is not { } session)
            return new(SavingsStatus.Unauthorized);
        return await snapshots.InSnapshotAsync(() => AuthorizedAsync(owner, session, action, token), token);
    }

    private async Task<SavingsResult<T>> WriteAsync<T>(Func<Scope, Task<SavingsResult<T>>> action, CancellationToken token)
        where T : class
    {
        if (current.UserId is not { } owner || current.SessionId is not { } session)
            return new(SavingsStatus.Unauthorized);
        return await sessions.WithAccountLockAsync<SavingsResult<T>>(owner, async _ =>
            await AuthorizedAsync(owner, session, action, token), token) ?? new(SavingsStatus.Unauthorized);
    }

    private async Task<SavingsResult<T>> AuthorizedAsync<T>(Guid owner, Guid session, Func<Scope, Task<SavingsResult<T>>> action,
        CancellationToken token) where T : class
    {
        var now = clock.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        if (await sessions.FindEligibleProfileAsync(owner, session, now.UtcDateTime, token) is null)
            return new(SavingsStatus.Unauthorized);
        var (currency, timezone) = await snapshots.PreferencesAsync(owner, token);
        return await action(new(owner, now, calendar.LocalDateAt(now, timezone), timezone, currency));
    }

    private static bool ValidPage(int page, int size) => page >= 1 && size is >= 1 and <= 100 && (page - 1L) * size <= int.MaxValue;
    private static bool IsDate(DateOnly date) => date >= TransactionRules.EarliestDate && date <= LatestDate;
    private static bool ValidRange(DateOnly? from, DateOnly? to) =>
        (from is null || IsDate(from.Value)) && (to is null || IsDate(to.Value)) && !(from > to);
    private static bool ValidOptionalAmount(decimal? amount) => amount is null || TransactionRules.IsValidAmount(amount.Value);
    private static bool TryReminder(string? input, out TimeOnly time)
    {
        time = DefaultReminder;
        return input is null || TimeOnly.TryParseExact(input, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }
    private static decimal Sum(IEnumerable<SavingsDateTotal> totals, SavingsPeriod period) =>
        totals.Where(item => item.Date >= period.Start && item.Date <= period.End).Sum(item => item.Amount);
    private static string? Format(decimal? amount) => amount is { } value ? FinancialAmounts.Format(value) : null;
    private static byte[] Hash<T>(T value) => SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value));
    private static bool Matches(byte[] a, byte[] b) => CryptographicOperations.FixedTimeEquals(a, b);
    private static SavingsResult<T> Invalid<T>(string error) where T : class => new(SavingsStatus.Invalid, Error: error);
    private static SavingsResult<T> Conflict<T>(string error) where T : class => new(SavingsStatus.Conflict, Error: error);
    private static SavingsResult<T> Missing<T>() where T : class => new(SavingsStatus.Missing);

    private sealed record Scope(Guid Owner, DateTimeOffset Now, DateOnly Today, string Zone, string Currency);
}

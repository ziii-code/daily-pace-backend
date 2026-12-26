using System.Text.Json.Serialization;
using Pace.Application.Finances;
using Pace.Domain.Entities;

namespace Pace.Application.Savings;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateSavingsPlanRequest([property: JsonRequired] Guid ClientSubmissionId,
    [property: JsonRequired] string Type, [property: JsonRequired] string Name, [property: JsonRequired] string Currency,
    [property: JsonRequired] DateOnly StartDate, [property: JsonRequired] string Frequency,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] decimal? TargetAmount = null, DateOnly? TargetDate = null,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] decimal? ExpectedContributionAmount = null,
    [property: JsonNumberHandling(JsonNumberHandling.Strict)] decimal? InitialSavedAmount = null, string? ReminderTime = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateSavingsContributionRequest([property: JsonRequired] Guid ClientSubmissionId,
    [property: JsonRequired, JsonNumberHandling(JsonNumberHandling.Strict)] decimal Amount,
    [property: JsonRequired] DateOnly ContributionDate, string? Notes = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateSavingsReminderRequest([property: JsonRequired] string ReminderTime);

public sealed record SavingsPlanQuery(string? Type, string? Status, string? Currency, int Page = 1, int PageSize = 20);
public sealed record SavingsHistoryQuery(DateOnly? From, DateOnly? To, int Page = 1, int PageSize = 20);

public sealed record SavingsContributionResponse(Guid Id, Guid PlanId, Guid ClientSubmissionId, string Amount,
    DateOnly ContributionDate, string? Notes, DateTime CreatedAt);

public sealed record SavingsPlanResponse(Guid Id, Guid ClientSubmissionId, string Type, string Name, string Currency,
    DateOnly StartDate, string Frequency, string? TargetAmount, DateOnly? TargetDate, string? ExpectedContributionAmount,
    string InitialSavedAmount, string TotalSaved, long ContributionCount, string Status, string? RemainingToTarget,
    decimal? ProgressPercent, DateOnly? CompletedOn, int? DaysRemaining, bool DeadlinePassed, bool CompletedLate,
    string? SuggestedContribution, int? RemainingScheduledPeriods, SavingsReminder Reminder, DateTime CreatedAt);

public sealed record SavingsPeriod(DateOnly Start, DateOnly End);
public sealed record SavingsPeriodResponse(DateOnly Start, DateOnly End, string Saved, string Outcome);
public sealed record SavingsCalendarDay(DateOnly Date, string Saved, long ContributionCount, string State);
public sealed record SavingsCalendarResponse(DateOnly From, DateOnly To, DateOnly LocalDate, string Timezone,
    IReadOnlyList<SavingsCalendarDay> Days, IReadOnlyList<SavingsPeriodResponse> Periods);
public sealed record SavingsReminder(bool Enabled, bool AllowedByPreferences, string LocalTime, string Timezone,
    string State, DateOnly? DueDate, DateTimeOffset? DueAt, bool EligibleNow, SavingsPeriodResponse? CurrentPeriod,
    SavingsPeriodResponse? LastClosedPeriod);
public sealed record SavingsOverview(string Currency, string TotalSaved, string InitialSaved, string Contributions,
    int PlanCount, int ActiveCount, int UpcomingCount, int OverdueCount, int CompletedCount, bool OtherCurrenciesPresent);
public sealed record SavingsTotals(decimal Amount, long Count, DateOnly? LatestDate);
public sealed record SavingsDateTotal(DateOnly Date, decimal Amount, long Count);
public sealed record SavingsPlanRow(SavingsPlan Plan, SavingsTotals Totals);

public enum SavingsStatus { Ok, Created, Unauthorized, Missing, Invalid, Conflict }
public sealed record SavingsResult<T>(SavingsStatus Status, T? Data = default, string? Error = null) where T : class;

public interface ISavingsStore
{
    Task PlanChangedAsync(SavingsPlan plan, (decimal Previous, decimal Saved)? progress, DateOnly today, DateTimeOffset now,
        CancellationToken token);
    Task<SavingsPlan?> FindPlanAsync(Guid owner, Guid id, CancellationToken token);
    Task<SavingsPlan?> FindPlanSubmissionAsync(Guid owner, Guid submission, CancellationToken token);
    Task<SavingsContribution?> FindContributionSubmissionAsync(Guid owner, Guid submission, CancellationToken token);
    Task<SavingsTotals> TotalsAsync(Guid owner, Guid plan, CancellationToken token);
    Task<IReadOnlyList<SavingsDateTotal>> DayTotalsAsync(Guid owner, Guid plan, DateOnly from, DateOnly to,
        CancellationToken token);
    Task<FinancialPage<SavingsPlanRow>> ListAsync(Guid owner, SavingsPlanQuery query, DateOnly today, CancellationToken token);
    Task<FinancialPage<SavingsContributionResponse>> HistoryAsync(Guid owner, Guid plan, SavingsHistoryQuery query,
        CancellationToken token);
    Task<SavingsOverview> SummaryAsync(Guid owner, string currency, DateOnly today, CancellationToken token);
    Task<bool> RemindersAllowedAsync(Guid owner, CancellationToken token);
    void Add(SavingsPlan plan);
    void Add(SavingsContribution contribution);
}

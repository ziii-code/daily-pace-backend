using System.Text.Json.Serialization;
using Pace.Domain.Entities;

namespace Pace.Application.Accounts;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class UpdateNotificationPreferencesRequest
{
    [JsonRequired] public bool NotificationsEnabled { get; init; }
    [JsonRequired] public bool DailySpendingReminder { get; init; }
    [JsonRequired] public bool ApproachingLimitAlert { get; init; }
    [JsonRequired] public bool OverspendingAlert { get; init; }
    [JsonRequired] public bool RemainingBalanceReminder { get; init; }
    [JsonRequired] public bool EndOfDaySummary { get; init; }
    [JsonRequired] public bool WeeklySpendingReport { get; init; }
    [JsonRequired] public bool SavingsGoalReminder { get; init; }
    [JsonRequired] public bool SpendingStreakReminder { get; init; }
    [JsonRequired] public bool PersonalRemindersEnabled { get; init; }
    [JsonRequired] public bool UpcomingReminderAlerts { get; init; }
    [JsonRequired] public bool OverdueReminderAlerts { get; init; }

    public NotificationSettings ToSettings() => new(NotificationsEnabled, DailySpendingReminder,
        ApproachingLimitAlert, OverspendingAlert, RemainingBalanceReminder, EndOfDaySummary,
        WeeklySpendingReport, SavingsGoalReminder, SpendingStreakReminder, PersonalRemindersEnabled,
        UpcomingReminderAlerts, OverdueReminderAlerts);
}

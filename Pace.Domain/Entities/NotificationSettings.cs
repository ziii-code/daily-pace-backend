namespace Pace.Domain.Entities;

public enum SpendingNotification
{
    DailySpendingReminder, ApproachingLimitAlert, OverspendingAlert, RemainingBalanceReminder,
    EndOfDaySummary, WeeklySpendingReport, SavingsGoalReminder, SpendingStreakReminder
}

public enum PersonalReminderAlert { Upcoming, Overdue }

public sealed record NotificationSettings(
    bool NotificationsEnabled,
    bool DailySpendingReminder,
    bool ApproachingLimitAlert,
    bool OverspendingAlert,
    bool RemainingBalanceReminder,
    bool EndOfDaySummary,
    bool WeeklySpendingReport,
    bool SavingsGoalReminder,
    bool SpendingStreakReminder,
    bool PersonalRemindersEnabled,
    bool UpcomingReminderAlerts,
    bool OverdueReminderAlerts)
{
    public bool Allows(SpendingNotification notification) => NotificationsEnabled && (notification switch
    {
        SpendingNotification.DailySpendingReminder => DailySpendingReminder,
        SpendingNotification.ApproachingLimitAlert => ApproachingLimitAlert,
        SpendingNotification.OverspendingAlert => OverspendingAlert,
        SpendingNotification.RemainingBalanceReminder => RemainingBalanceReminder,
        SpendingNotification.EndOfDaySummary => EndOfDaySummary,
        SpendingNotification.WeeklySpendingReport => WeeklySpendingReport,
        SpendingNotification.SavingsGoalReminder => SavingsGoalReminder,
        SpendingNotification.SpendingStreakReminder => SpendingStreakReminder,
        _ => false
    });

    public bool Allows(PersonalReminderAlert alert) => PersonalRemindersEnabled && (alert switch
    {
        PersonalReminderAlert.Upcoming => UpcomingReminderAlerts,
        PersonalReminderAlert.Overdue => OverdueReminderAlerts,
        _ => false
    });
}

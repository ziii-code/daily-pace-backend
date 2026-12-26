using Pace.Domain.Preferences;

namespace Pace.Domain.Entities;

public sealed class UserPreferences
{
    public const string DefaultTheme = "system";
    public const string LightTheme = "light";
    public const string DarkTheme = "dark";

    private UserPreferences() { }

    public UserPreferences(Guid userId, DateTime now)
    {
        UserId = userId;
        CreatedAt = UpdatedAt = now;
    }

    public Guid UserId { get; private set; }
    public string Theme { get; private set; } = DefaultTheme;
    public string Currency { get; private set; } = RegionalPreferences.DefaultCurrency;
    public string Timezone { get; private set; } = RegionalPreferences.DefaultTimezone;
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    // Null makes a new or reconfigured account eligible on the next scheduler pass.
    public DateTime? NextFinancialCheckUtc { get; private set; }

    public void ScheduleFinancialCheck(DateTimeOffset due) => NextFinancialCheckUtc = due.UtcDateTime;

    public NotificationSchedule? Schedule { get; private set; }

    public void SetSchedule(NotificationSchedule schedule, DateTime now)
    {
        if ((Schedule ?? new NotificationSchedule()) == schedule)
            return;
        Schedule = schedule;
        UpdatedAt = now;
        RequestFinancialCheck();
    }

    public void RequestFinancialCheck() => NextFinancialCheckUtc = null;

    public bool NotificationsEnabled { get; private set; } = true;
    public bool DailySpendingReminder { get; private set; } = true;
    public bool ApproachingLimitAlert { get; private set; } = true;
    public bool OverspendingAlert { get; private set; } = true;
    public bool RemainingBalanceReminder { get; private set; }
    public bool EndOfDaySummary { get; private set; } = true;
    public bool WeeklySpendingReport { get; private set; } = true;
    public bool SavingsGoalReminder { get; private set; } = true;
    public bool SpendingStreakReminder { get; private set; } = true;
    public bool PersonalRemindersEnabled { get; private set; } = true;
    public bool UpcomingReminderAlerts { get; private set; } = true;
    public bool OverdueReminderAlerts { get; private set; } = true;

    public NotificationSettings GetNotifications() => new(NotificationsEnabled, DailySpendingReminder,
        ApproachingLimitAlert, OverspendingAlert, RemainingBalanceReminder, EndOfDaySummary,
        WeeklySpendingReport, SavingsGoalReminder, SpendingStreakReminder, PersonalRemindersEnabled,
        UpcomingReminderAlerts, OverdueReminderAlerts);

    public void SetNotifications(NotificationSettings notifications, DateTime now)
    {
        if (GetNotifications() == notifications)
        {
            return;
        }

        NextFinancialCheckUtc = null;
        NotificationsEnabled = notifications.NotificationsEnabled;
        DailySpendingReminder = notifications.DailySpendingReminder;
        ApproachingLimitAlert = notifications.ApproachingLimitAlert;
        OverspendingAlert = notifications.OverspendingAlert;
        RemainingBalanceReminder = notifications.RemainingBalanceReminder;
        EndOfDaySummary = notifications.EndOfDaySummary;
        WeeklySpendingReport = notifications.WeeklySpendingReport;
        SavingsGoalReminder = notifications.SavingsGoalReminder;
        SpendingStreakReminder = notifications.SpendingStreakReminder;
        PersonalRemindersEnabled = notifications.PersonalRemindersEnabled;
        UpcomingReminderAlerts = notifications.UpcomingReminderAlerts;
        OverdueReminderAlerts = notifications.OverdueReminderAlerts;
        UpdatedAt = now;
    }

    public void SetTheme(string theme, DateTime now)
    {
        if (theme is not (DefaultTheme or LightTheme or DarkTheme))
        {
            throw new ArgumentException("Choose system, light, or dark.", nameof(theme));
        }

        if (Theme != theme)
        {
            Theme = theme;
            UpdatedAt = now;
        }
    }

    public void SetCurrency(string currency, DateTime now)
    {
        if (!RegionalPreferences.IsSupportedCurrency(currency))
        {
            throw new ArgumentException("Choose a supported uppercase currency code.", nameof(currency));
        }

        if (Currency != currency)
        {
            NextFinancialCheckUtc = null;
            Currency = currency;
            UpdatedAt = now;
        }
    }

    public void SetTimezone(string timezone, DateTime now)
    {
        if (RegionalPreferences.FindTimezone(timezone) is null)
        {
            throw new ArgumentException("Choose a valid IANA time zone identifier.", nameof(timezone));
        }

        if (Timezone != timezone)
        {
            NextFinancialCheckUtc = null;
            Timezone = timezone;
            UpdatedAt = now;
        }
    }
}

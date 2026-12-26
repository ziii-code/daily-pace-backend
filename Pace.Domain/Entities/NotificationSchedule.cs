using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Pace.Domain.Entities;

// Existing switches govern expense reminders, both summaries and the savings reminder group.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NotificationSchedule
{
    private const string LocalTime = "([01][0-9]|2[0-3]):[0-5][0-9]";

    public bool IncomeReminder { get; init; } = true;
    public bool ExpenseReminder { get; init; } = true;
    public bool FinancialCheckIn { get; init; } = true;
    public bool SavingsContributionReminder { get; init; } = true;
    public bool MissedContributionAlert { get; init; } = true;
    public bool PartialContributionAlert { get; init; } = true;
    public bool SavingsMilestones { get; init; } = true;
    public bool SavingsCompletion { get; init; } = true;

    [Required, RegularExpression(LocalTime)] public string IncomeTime { get; init; } = "12:00";
    [Required, RegularExpression(LocalTime)] public string ExpenseTime { get; init; } = "16:00";
    [Required, RegularExpression(LocalTime)] public string CheckInTime { get; init; } = "20:00";
    [Required, RegularExpression(LocalTime)] public string EndOfDayTime { get; init; } = "21:00";
    [Required, RegularExpression(LocalTime)] public string WeeklyTime { get; init; } = "21:00";
    [Required, RegularExpression(LocalTime)] public string ContributionAlertTime { get; init; } = "09:00";
}

public sealed record NotificationSummary(DateOnly From, DateOnly Through, string Income, string Expenses,
    string Net, string SavingsContributions);

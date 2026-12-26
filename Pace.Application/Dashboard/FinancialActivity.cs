namespace Pace.Application.Dashboard;

public sealed record NoSpendConfirmation(DateOnly Date, DashboardStreak Streak);
public sealed record FinancialNotificationItem(Guid Id, string Kind, DateOnly PeriodDate, string? Currency,
    int? Milestone, DateTime CreatedAt, DateTime? ReadAt, Guid? SavingsPlanId = null, Pace.Domain.Entities.NotificationSummary? Summary = null,
    Guid? ReminderId = null)
{
    public string DeepLink => NotificationLinks.For(Id, ReminderId, SavingsPlanId);
}

public static class NotificationLinks
{
    public static string For(Guid notification, Guid? reminder, Guid? savings) =>
        reminder.HasValue ? $"/reminders/{reminder:D}" :
        savings.HasValue ? $"/savings/plans/{savings:D}" : $"/notifications/{notification:D}";
}
public sealed record FinancialNotificationPage(IReadOnlyList<FinancialNotificationItem> Items, int Page, int PageSize,
    bool HasMore);
public sealed record NotificationSync(int Created);

public enum FinancialActivityStatus { Ok, Unauthorized, Missing, ExpenseExists }
public sealed record FinancialActivityResult<T>(FinancialActivityStatus Status, T? Data = default);

public interface IFinancialNotificationEvaluator
{
    // Called within the owner's account transaction, including any pending financial changes.
    Task<int> EvaluateAsync(Guid owner, DateTimeOffset now, CancellationToken token);
}

public interface IFinancialActivityStore
{
    Task<FinancialActivityResult<NoSpendConfirmation>> ConfirmAsync(Guid owner, Guid session, CancellationToken token);
    Task<FinancialActivityResult<FinancialNotificationPage>> ListAsync(Guid owner, Guid session, int page, int pageSize,
        bool unreadOnly, CancellationToken token);
    Task<FinancialActivityResult<NotificationSync>> SyncAsync(Guid owner, Guid session, CancellationToken token);
    Task<FinancialActivityResult<bool>> MarkReadAsync(Guid owner, Guid session, Guid id, CancellationToken token);
}

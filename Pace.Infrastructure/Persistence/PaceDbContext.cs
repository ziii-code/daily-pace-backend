using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pace.Domain.Entities;
using Pace.Application.Accounts;
using Pace.Infrastructure.Email.Outbox;

namespace Pace.Infrastructure.Persistence;

public class PaceDbContext : DbContext
{
    private readonly int deliveryLimit;

    public PaceDbContext(
        DbContextOptions<PaceDbContext> options, EmailOptions? emailOptions = null,
        ILogger<PaceDbContext>? logger = null)
        : base(options)
    {
        deliveryLimit = emailOptions?.MaxActiveDeliveries ?? 1000;
        if (logger != null)
            SaveChangesFailed += (_, failure) => logger.LogError("Database write failed ({FailureType})",
                failure.Exception.GetBaseException().GetType().Name);
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<UserPreferences> UserPreferences => Set<UserPreferences>();
    public DbSet<EmailVerificationCode> EmailVerificationCodes => Set<EmailVerificationCode>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PasswordResetChallenge> PasswordResetChallenges => Set<PasswordResetChallenge>();
    public DbSet<PasswordResetAttempt> PasswordResetAttempts => Set<PasswordResetAttempt>();
    public DbSet<FinancialCategory> FinancialCategories => Set<FinancialCategory>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<Income> Incomes => Set<Income>();
    public DbSet<MonthlyBudget> MonthlyBudgets => Set<MonthlyBudget>();
    public DbSet<OpeningFunds> OpeningFunds => Set<OpeningFunds>();
    public DbSet<SavingsPlan> SavingsPlans => Set<SavingsPlan>();
    public DbSet<SavingsContribution> SavingsContributions => Set<SavingsContribution>();
    public DbSet<SpendingPlanRevision> SpendingPlanRevisions => Set<SpendingPlanRevision>();
    public DbSet<NoSpendDay> NoSpendDays => Set<NoSpendDay>();
    public DbSet<FinancialNotification> FinancialNotifications => Set<FinancialNotification>();

    public DbSet<PersonalReminder> PersonalReminders => Set<PersonalReminder>();
    public DbSet<PushDevice> PushDevices => Set<PushDevice>();
    public DbSet<PushDelivery> PushDeliveries => Set<PushDelivery>();

    // Persist the inbox event and one job per current device in the same transaction.
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var deliveries = ChangeTracker.Entries<OutgoingEmail>().Count(e => e.State == EntityState.Added);
        if (deliveries > 0)
        {
            if (Database.CurrentTransaction is null)
                throw new InvalidOperationException("Email enqueue requires an account transaction.");
            if (!await EmailQuota.ReserveAsync(this, EmailCapacity.Deliveries, deliveries, deliveryLimit, cancellationToken))
                throw new EmailCapacityException();
        }
        var added = ChangeTracker.Entries<FinancialNotification>()
            .Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToArray();
        foreach (var group in added.GroupBy(n => n.UserId))
        {
            var owner = group.Key;
            var devices = await PushDevices.AsNoTracking().Where(d => d.UserId == owner)
                .Select(d => new { d.Id, d.ExpiresAt }).ToListAsync(cancellationToken);
            foreach (var notification in group)
            foreach (var device in devices)
            {
                if (device.ExpiresAt <= notification.CreatedAt)
                    continue;
                PushDeliveries.Add(new PushDelivery
                {
                    NotificationId = notification.Id, DeviceId = device.Id, AvailableAt = notification.CreatedAt
                });
            }
        }
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        EmailCapacity.Configure(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PaceDbContext).Assembly);
    }
}

using Microsoft.EntityFrameworkCore;
using Pace.Domain.Entities;

namespace Pace.Infrastructure.Persistence;

public class PaceDbContext : DbContext
{
    public PaceDbContext(
        DbContextOptions<PaceDbContext> options)
        : base(options)
    {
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
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PaceDbContext).Assembly);
    }
}

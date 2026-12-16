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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PaceDbContext).Assembly);
    }
}

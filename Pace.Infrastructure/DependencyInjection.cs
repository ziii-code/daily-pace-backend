using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pace.Application.Accounts;
using Pace.Application.Budgets;
using Pace.Application.Calendar;
using Pace.Application.Dashboard;
using Pace.Application.Expenses;
using Pace.Application.Incomes;
using Pace.Application.Savings;
using Pace.Application.Finances;
using Pace.Infrastructure.Email;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Security;
using Pace.Infrastructure.Push;

namespace Pace.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddEmailVerification(this IServiceCollection services,
        IConfiguration configuration, bool development)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(provider => new VerificationCodeProtector(
            configuration["EmailVerification:HmacKey"], provider.GetRequiredService<ILogger<VerificationCodeProtector>>()));
        services.AddSingleton<IVerificationCodeProtector>(provider => provider.GetRequiredService<VerificationCodeProtector>());
        services.AddSingleton<IPasswordResetSecrets, PasswordResetSecrets>();
        services.AddScoped<IEmailVerificationStore, EmailVerificationStore>();
        services.AddScoped<IPasswordResetStore, PasswordResetStore>();
        var emailProvider = configuration["EmailVerification:Provider"] ?? "Smtp";
        switch (emailProvider)
        {
            case "Smtp":
                services.AddScoped<AccountEmailSender>(provider => new SmtpEmailSender(
                    configuration, development, provider.GetRequiredService<ILogger<SmtpEmailSender>>()));
                break;
            case "Resend":
                var settings = new ResendEmailSettings(configuration);
                services.AddHttpClient(ResendEmailSender.ClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
                    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
                    .RemoveAllLoggers();
                services.AddScoped<AccountEmailSender>(provider => new ResendEmailSender(
                    provider.GetRequiredService<IHttpClientFactory>().CreateClient(ResendEmailSender.ClientName),
                    settings, provider.GetRequiredService<ILogger<ResendEmailSender>>()));
                break;
            case "Mailgun":
                var mailgun = new MailgunEmailSettings(configuration);
                services.AddHttpClient(MailgunEmailSender.ClientName, client => client.Timeout = TimeSpan.FromSeconds(10))
                    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
                    .RemoveAllLoggers();
                services.AddScoped<AccountEmailSender>(provider => new MailgunEmailSender(
                    provider.GetRequiredService<IHttpClientFactory>().CreateClient(MailgunEmailSender.ClientName),
                    mailgun, provider.GetRequiredService<ILogger<MailgunEmailSender>>()));
                break;
            default:
                throw new InvalidOperationException("EmailVerification:Provider must be Smtp, Resend or Mailgun.");
        }
        services.AddScoped<IEmailSender>(provider => provider.GetRequiredService<AccountEmailSender>());
        services.AddScoped<IPasswordRecoveryEmailSender>(provider => provider.GetRequiredService<AccountEmailSender>());
        services.AddScoped<EmailVerificationService>();
        services.AddScoped<PasswordResetService>();
        services.AddScoped<PasswordCredentialUpdater>();
        return services;
    }

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "MySQL requires the ConnectionStrings:DefaultConnection configuration setting.");
        }

        services.AddScoped<IUserRegistrationStore, UserRegistrationStore>();
        services.AddScoped<IUserPreferencesStore, UserPreferencesStore>();
        services.AddScoped<IFinancialCategoryStore, FinancialCategoryStore>();
        services.AddScoped<FinancialCategoryService>();
        services.AddSingleton<UserCalendar>();
        services.AddScoped<IExpenseStore, ExpenseStore>();
        services.AddScoped<IDashboardSnapshotStore, DashboardSnapshotStore>();
        services.AddScoped<DashboardService>();
        services.AddScoped<IFinancialNotificationEvaluator, FinancialNotificationEvaluator>();
        services.AddScoped<FinancialNotificationSchedule>();
        services.AddSingleton<PushSettings>();
        services.AddScoped<PushDispatcher>();
        services.AddHttpClient<IPushSender, WebPushSender>(client => client.Timeout = TimeSpan.FromSeconds(15))
            .RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(PushEndpoint.Handler);
        services.AddScoped<IFinancialActivityStore, FinancialActivityStore>();
        services.AddScoped<ExpenseService>();
        services.AddScoped<IIncomeStore, IncomeStore>();
        services.AddScoped<IncomeService>();
        services.AddScoped<IIncomeSourceQueries, IncomeSourceQueries>();
        services.AddScoped<IFinancialQueries, FinancialQueries>();
        services.AddScoped<FinancialReadService>();
        services.AddScoped<ISpendingPlanStore, SpendingPlanStore>();
        services.AddScoped<IFundingStore, FundingStore>();
        services.AddScoped<OpeningFundsService>();
        services.AddScoped<ISavingsStore, SavingsStore>();
        services.AddScoped<SavingsService>();
        services.AddScoped<SpendingPlanService>();
        services.AddSingleton<IPasswordHasher<string>, PasswordHasher<string>>();
        services.AddScoped<IRegistrationPasswordHasher, RegistrationPasswordHasher>();
        services.AddSingleton<ILoginPasswordVerifier, LoginPasswordVerifier>();
        services.AddScoped<ILoginStore, LoginStore>();
        services.AddScoped<SessionStore>();
        services.AddScoped<ISessionStore>(provider => provider.GetRequiredService<SessionStore>());
        services.AddScoped<IBrowserSessionStore>(provider => provider.GetRequiredService<SessionStore>());
        services.AddSingleton<IRefreshTokenSecrets, RefreshTokenSecrets>();
        // A duplicate-key exception includes the submitted email even with EF sensitive
        // logging off. Replace the raw failure event with a category-only diagnostic.
        return services.AddDbContext<PaceDbContext>(options => options.UseMySQL(connectionString)
            .ConfigureWarnings(w => w.Ignore(CoreEventId.SaveChangesFailed)));
    }
}

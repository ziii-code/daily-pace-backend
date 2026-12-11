using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pace.Application.Accounts;
using Pace.Infrastructure.Email;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Security;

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
        services.AddScoped(provider => new SmtpEmailSender(
            configuration, development, provider.GetRequiredService<ILogger<SmtpEmailSender>>()));
        services.AddScoped<IEmailSender>(provider => provider.GetRequiredService<SmtpEmailSender>());
        services.AddScoped<IPasswordRecoveryEmailSender>(provider => provider.GetRequiredService<SmtpEmailSender>());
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
        services.AddSingleton<IPasswordHasher<string>, PasswordHasher<string>>();
        services.AddScoped<IRegistrationPasswordHasher, RegistrationPasswordHasher>();
        services.AddSingleton<ILoginPasswordVerifier, LoginPasswordVerifier>();
        services.AddScoped<ILoginStore, LoginStore>();
        services.AddScoped<ISessionStore, SessionStore>();
        services.AddSingleton<IRefreshTokenSecrets, RefreshTokenSecrets>();
        return services.AddDbContext<PaceDbContext>(options => options.UseMySQL(connectionString));
    }
}

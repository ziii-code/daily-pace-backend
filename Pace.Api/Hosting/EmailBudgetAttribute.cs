using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Pace.Api.Authentication;
using Pace.Api.Controllers;
using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Api.Hosting;

public sealed class EmailThrottle(TimeProvider clock) : CredentialThrottle(clock, accountLimit: 8, addressLimit: 30);

// Apply after binding, without reading request streams or resolving an account.
[AttributeUsage(AttributeTargets.Method)]
public sealed class EmailBudgetAttribute : ActionFilterAttribute
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        var email = context.ActionArguments["request"] switch
        {
            RegistrationRequest registration => registration.Email,
            VerifyEmailRequest verification => verification.Email,
            ResendVerificationRequest resend => resend.Email,
            ForgotPasswordRequest recovery => recovery.Email,
            _ => throw new InvalidOperationException("Email budget requires an email request.")
        };
        var http = context.HttpContext;
        var operation = context.ActionDescriptor.Id;
        email = email?.Trim();
        var target = email is { Length: <= User.EmailMaxLength } ? User.NormalizeEmail(email) : "";
        var throttle = http.RequestServices.GetRequiredService<EmailThrottle>();
        if (!throttle.TryAcquire(operation + ":" + AbuseProtection.AddressKey(http), operation + ":" + target, out var retrySeconds))
        {
            AbuseProtection.Rejected(http, "email", retrySeconds);
            context.Result = new StatusCodeResult(StatusCodes.Status429TooManyRequests);
        }
    }
}

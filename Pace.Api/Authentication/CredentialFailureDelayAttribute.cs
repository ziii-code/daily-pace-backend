using System.Diagnostics;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Pace.Api.Authentication;

// Missing accounts and absent challenges can skip locks and writes. Pad only
// rejected credentials, after the transaction has closed. Slow paths can exceed this floor.
[AttributeUsage(AttributeTargets.Method)]
public sealed class CredentialFailureDelayAttribute : ActionFilterAttribute
{
    internal static readonly TimeSpan Minimum = TimeSpan.FromMilliseconds(200);

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var start = Stopwatch.GetTimestamp();
        var executed = await next();
        if (executed.Result is not IStatusCodeActionResult { StatusCode: 400 or 401 }) return;
        var remaining = Minimum - Stopwatch.GetElapsedTime(start);
        if (remaining > TimeSpan.Zero)
            await Task.Delay(remaining, context.HttpContext.RequestAborted);
    }
}

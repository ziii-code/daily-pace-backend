using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Accounts;

namespace Pace.Api.Controllers;

[ApiController, Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public abstract class NotificationAccountController(ICurrentUser current, ISessionStore sessions, TimeProvider clock)
    : ControllerBase
{
    protected async Task<IActionResult> LockedAsync(Func<Guid, DateTimeOffset, Task<IActionResult>> action,
        CancellationToken token)
    {
        if (current.UserId is not { } owner || current.SessionId is not { } session)
            return Unauthorized();

        return await sessions.WithAccountLockAsync<IActionResult>(owner, async _ =>
        {
            var now = clock.GetUtcNow();
            if (await sessions.FindEligibleProfileAsync(owner, session, now.UtcDateTime, token) is null)
                return Unauthorized();
            return await action(owner, now);
        }, token) ?? Unauthorized();
    }
}

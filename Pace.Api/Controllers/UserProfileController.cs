using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Accounts;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/users")]
public sealed class UserProfileController(UserProfileService profiles) : ControllerBase
{
    [HttpPut("me")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [EndpointSummary("Update the authenticated user's profile")]
    [EndpointDescription("Updates first name, last name and nickname. Omit the nickname or send null or blank to clear it.")]
    [ProducesResponseType<AccountProfile>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AccountProfile>> Update(UpdateProfileRequest request, CancellationToken cancellationToken)
    {
        var profile = await profiles.UpdateAsync(request, cancellationToken);
        return profile is null ? Unauthorized() : Ok(profile);
    }
}

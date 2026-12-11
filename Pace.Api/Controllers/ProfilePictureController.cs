using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pace.Application.Accounts;
using Pace.Application.Storage;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/users/me/profile-picture")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ProfilePictureController(ProfilePictureService pictures) : ControllerBase
{
    private const int MaxRequestBytes = ProfilePictureService.MaxUploadBytes + 64 * 1024;

    [HttpPost]
    [EnableRateLimiting("profile-picture")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes, ValueCountLimit = 8)]
    [EndpointSummary("Upload or replace the authenticated user's profile picture")]
    [EndpointDescription("Send a JPEG, PNG or WebP file up to 5 MiB in the file field. Animated images are rejected.")]
    [ProducesResponseType<AccountProfile>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Upload([FromForm] ProfilePictureForm form, CancellationToken cancellationToken)
    {
        if (form.File is null || form.File.Length == 0)
        {
            ModelState.AddModelError("file", "Select a nonempty image.");
            return ValidationProblem(ModelState);
        }
        if (form.File.Length > ProfilePictureService.MaxUploadBytes)
        {
            return Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "The image is too large.");
        }

        try
        {
            using var source = form.File.OpenReadStream();
            var result = await pictures.UploadAsync(source, cancellationToken);
            switch (result.Status)
            {
                case PictureStatus.Success: return Ok(result.Profile);
                case PictureStatus.Unauthorized: return Unauthorized();
                case PictureStatus.TooLarge:
                    return Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "The image exceeds size or dimension limits.");
                case PictureStatus.Unsupported:
                    return Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "The image format or animation is unsupported.");
                case PictureStatus.Busy:
                    Response.Headers.RetryAfter = "1";
                    return StatusCode(StatusCodes.Status429TooManyRequests);
                default:
                    ModelState.AddModelError("file", "The image could not be decoded.");
                    return ValidationProblem(ModelState);
            }
        }
        catch (FileStorageException)
        {
            return StorageUnavailable();
        }
    }

    [HttpGet]
    [EndpointSummary("Read the authenticated user's private profile picture")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, ProfilePictureService.ContentType)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Read(CancellationToken cancellationToken)
    {
        try
        {
            var result = await pictures.ReadAsync(cancellationToken);
            if (result.Status == PictureStatus.Success)
            {
                Response.Headers.XContentTypeOptions = "nosniff";
                return File(result.Content!, ProfilePictureService.ContentType);
            }
            return result.Status == PictureStatus.Unauthorized ? Unauthorized() : NotFound();
        }
        catch (FileStorageException)
        {
            return StorageUnavailable();
        }
    }

    [HttpDelete]
    [EndpointSummary("Remove the authenticated user's profile picture")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Remove(CancellationToken cancellationToken) =>
        await pictures.DeleteAsync(cancellationToken) == PictureStatus.Unauthorized ? Unauthorized() : NoContent();

    private ObjectResult StorageUnavailable() =>
        Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Picture storage is temporarily unavailable.");
}

public sealed class ProfilePictureForm
{
    [Required]
    [FromForm(Name = "file")]
    public IFormFile? File { get; init; }
}

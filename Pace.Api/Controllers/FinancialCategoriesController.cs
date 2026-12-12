using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Pace.Application.Accounts;
using Pace.Domain.Entities;

namespace Pace.Api.Controllers;

[ApiController]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/categories")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public sealed class FinancialCategoriesController(FinancialCategoryService categories) : ControllerBase
{
    [HttpGet]
    [EndpointSummary("List shared and private financial categories")]
    [EndpointDescription("Optionally filter by type (income or expense). Archived categories are excluded unless includeArchived=true. Ordered by type, normalized name, then ID.")]
    [ProducesResponseType<IReadOnlyList<CategoryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<CategoryResponse>>> List([FromQuery] string? type,
        CancellationToken cancellationToken, [FromQuery] bool includeArchived = false)
    {
        if (Request.Query.ContainsKey(nameof(type)) && !FinancialCategory.IsValidType(type))
        {
            ModelState.AddModelError(nameof(type), "Choose income or expense.");
            return ValidationProblem(ModelState);
        }

        var result = await categories.ListAsync(type, includeArchived, cancellationToken);
        return result is null ? Unauthorized() : Ok(result);
    }

    [HttpGet("{id:guid}", Name = nameof(GetCategory))]
    [EndpointSummary("Get a visible financial category, including archived categories")]
    [ProducesResponseType<CategoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CategoryResponse>> GetCategory(Guid id, CancellationToken cancellationToken) =>
        Respond(await categories.GetAsync(id, cancellationToken));

    [HttpPost]
    [EndpointSummary("Create a private financial category")]
    [ProducesResponseType<CategoryResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CategoryResponse>> Create(CreateCategoryRequest request, CancellationToken cancellationToken)
    {
        ValidateAppearance(request.Name, request.Icon, request.Color);
        if (!FinancialCategory.IsValidType(request.Type))
            ModelState.AddModelError("type", "Choose income or expense.");
        if (!ModelState.IsValid)
            return ValidationProblem(ModelState);

        var result = await categories.CreateAsync(request, cancellationToken);
        return result.Category is { } category
            ? CreatedAtRoute(nameof(GetCategory), new { category.Id }, category)
            : Respond(result);
    }

    [HttpPut("{id:guid}")]
    [EndpointSummary("Update a private category's name, icon and color")]
    [ProducesResponseType<CategoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CategoryResponse>> Update(Guid id, UpdateCategoryRequest request, CancellationToken cancellationToken)
    {
        ValidateAppearance(request.Name, request.Icon, request.Color);
        return ModelState.IsValid
            ? Respond(await categories.UpdateAsync(id, request, cancellationToken))
            : ValidationProblem(ModelState);
    }

    [HttpPatch("{id:guid}/archive")]
    [EndpointSummary("Archive a private category")]
    [ProducesResponseType<CategoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<ActionResult<CategoryResponse>> Archive(Guid id, CancellationToken cancellationToken) =>
        SetArchived(id, true, cancellationToken);

    [HttpPatch("{id:guid}/restore")]
    [EndpointSummary("Restore an archived private category")]
    [ProducesResponseType<CategoryResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<ActionResult<CategoryResponse>> Restore(Guid id, CancellationToken cancellationToken) =>
        SetArchived(id, false, cancellationToken);

    private async Task<ActionResult<CategoryResponse>> SetArchived(Guid id, bool archived, CancellationToken token)
    {
        if (HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
        {
            ModelState.AddModelError("body", "This operation does not accept a request body.");
            return ValidationProblem(ModelState);
        }

        return Respond(await categories.SetArchivedAsync(id, archived, token));
    }

    private void ValidateAppearance(string? name, string? icon, string? color)
    {
        if (!FinancialCategory.IsValidName(name))
            ModelState.AddModelError("name", "Enter a category name of up to 60 characters after trimming.");
        if (!FinancialCategory.IsValidIcon(icon))
            ModelState.AddModelError("icon", "Choose a supported icon identifier.");
        if (!FinancialCategory.IsValidColor(color))
            ModelState.AddModelError("color", "Enter a hexadecimal color in #RRGGBB format.");
    }

    private ActionResult<CategoryResponse> Respond(CategoryResult result) => result.Status switch
    {
        CategoryStatus.Success => Ok(result.Category),
        CategoryStatus.Unauthorized => Unauthorized(),
        CategoryStatus.Missing => Problem(statusCode: 404, title: "Category not found."),
        CategoryStatus.Forbidden => Problem(statusCode: 403, title: "System categories cannot be modified."),
        CategoryStatus.Duplicate => Problem(statusCode: 409, title: "A category with that name and type already exists."),
        _ => throw new InvalidOperationException("Unexpected category result.")
    };
}

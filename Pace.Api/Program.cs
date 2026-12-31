using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using Pace.Api;
using Pace.Api.Authentication;
using Pace.Api.Hosting;
using Pace.Application.Accounts;
using Pace.Application.Budgets;
using Pace.Application.Dashboard;
using Pace.Application.Expenses;
using Pace.Application.Incomes;
using Pace.Domain.Preferences;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Security;
using Pace.Infrastructure.Email.Outbox;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Storage;

const string documentationTitle = "Daily Pace API v1";

var migrate = args is ["--migrate"];
var builder = WebApplication.CreateBuilder(migrate ? [] : args);

if (migrate)
{
    var connection = builder.Configuration.GetConnectionString("MigrationConnection");
    if (string.IsNullOrWhiteSpace(connection))
    {
        Console.Error.WriteLine("ConnectionStrings:MigrationConnection is required for the migration command.");
        return 1;
    }

    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
    try
    {
        await DatabaseMigrationCommand.ApplyAsync(connection, timeout.Token);
        Console.WriteLine("Database migrations are up to date.");
        return 0;
    }
    catch (Exception)
    {
        Console.Error.WriteLine("Database migration failed. Verify the target, privileges, and migration history before retrying.");
        return 1;
    }
}

DeploymentHosting.ConfigurePort(builder);
var railwayIngress = RailwayIngress.Configure(builder);
builder.Services.AddDeploymentHosting(builder.Configuration, builder.Environment);

// Add services to the container.

builder.Services.AddControllers().AddJsonOptions(options =>
    options.AllowInputFormatterExceptionMessages = false);
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi(options =>
{
    options.AddSchemaTransformer((schema, context, _) =>
    {
        var requestType = context.JsonTypeInfo.Type;
        if (requestType == typeof(UpdateCurrencyRequest) || requestType == typeof(UpdateTimezoneRequest))
        {
            schema.AdditionalPropertiesAllowed = false;
        }

        if (requestType == typeof(CreateCategoryRequest) || requestType == typeof(UpdateCategoryRequest))
        {
            schema.AdditionalPropertiesAllowed = false;
            if (schema.Properties?.TryGetValue("icon", out var icon) == true && icon is OpenApiSchema iconSchema)
            {
                iconSchema.Enum = FinancialCategory.SupportedIcons.Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
            }
            if (schema.Properties?.TryGetValue("type", out var type) == true && type is OpenApiSchema typeSchema)
            {
                typeSchema.Enum = [JsonValue.Create(FinancialCategory.Expense)!, JsonValue.Create(FinancialCategory.Income)!];
            }
        }

        if (requestType == typeof(CreateExpenseRequest) || requestType == typeof(UpdateExpenseRequest) ||
            requestType == typeof(ExpenseResponse) || requestType == typeof(CreateIncomeRequest) ||
            requestType == typeof(UpdateIncomeRequest) || requestType == typeof(IncomeResponse))
        {
            if (requestType != typeof(ExpenseResponse) && requestType != typeof(IncomeResponse))
            {
                schema.AdditionalPropertiesAllowed = false;
                if (schema.Properties?.TryGetValue("amount", out var amount) == true && amount is OpenApiSchema amountSchema)
                {
                    amountSchema.Minimum = "0.01";
                    amountSchema.Maximum = TransactionRules.MaxAmount.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    amountSchema.MultipleOf = 0.01m;
                }
                if (schema.Properties?.TryGetValue("description", out var description) == true && description is OpenApiSchema descriptionSchema)
                    descriptionSchema.Description = "Optional. Up to 200 characters after trimming.";
                if (schema.Properties?.TryGetValue("notes", out var notes) == true && notes is OpenApiSchema notesSchema)
                    notesSchema.Description = "Optional. Up to 500 characters after trimming.";
            }
            if (schema.Properties?.TryGetValue("paymentMethod", out var method) == true && method is OpenApiSchema methodSchema)
                methodSchema.Enum = TransactionRules.PaymentMethods.Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
            if (schema.Properties?.TryGetValue("currency", out var expenseCurrency) == true && expenseCurrency is OpenApiSchema currencySchema)
                currencySchema.Enum = RegionalPreferences.SupportedCurrencies.Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
        }

        if (requestType == typeof(DashboardPace) &&
            schema.Properties?.TryGetValue("status", out var paceStatus) == true && paceStatus is OpenApiSchema paceStatusSchema)
        {
            paceStatusSchema.Enum = FinancialProgress.Statuses.Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
        }

        if (requestType == typeof(CreateBudgetRequest) || requestType == typeof(CreateFundedBudgetRequest) ||
            requestType == typeof(UpdateBudgetRequest) ||
            requestType == typeof(SetAllowanceRequest))
        {
            schema.AdditionalPropertiesAllowed = false;
            if (schema.Properties?.TryGetValue("month", out var month) == true && month is OpenApiSchema monthSchema)
                monthSchema.Pattern = "^[0-9]{4}-(0[1-9]|1[0-2])$";
            if (schema.Properties?.TryGetValue("mode", out var mode) == true && mode is OpenApiSchema modeSchema)
                modeSchema.Enum = [JsonValue.Create(SpendingPlanRevision.None)!, JsonValue.Create(SpendingPlanRevision.Manual)!,
                    JsonValue.Create(SpendingPlanRevision.Automatic)!];
            var amountField = requestType == typeof(SetAllowanceRequest) ? "dailyAmount" : "amount";
            if (schema.Properties?.TryGetValue(amountField, out var amount) == true && amount is OpenApiSchema amountSchema)
            {
                amountSchema.Minimum = "0.01";
                amountSchema.Maximum = TransactionRules.MaxAmount.ToString(System.Globalization.CultureInfo.InvariantCulture);
                amountSchema.MultipleOf = 0.01m;
            }
        }

        if ((requestType == typeof(UpdateCurrencyRequest) || requestType == typeof(FullPreferencesResponse)) &&
            schema.Properties?.TryGetValue("currency", out var currency) == true && currency is OpenApiSchema code)
        {
            code.Enum = RegionalPreferences.SupportedCurrencies.Select(value => (JsonNode)JsonValue.Create(value)!).ToList();
        }

        return Task.CompletedTask;
    });
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info.Title = documentationTitle;
        if (railwayIngress)
        {
            document.Servers = [new OpenApiServer { Url = "/" }];
        }
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT"
        };
        document.Components.SecuritySchemes["BrowserSession"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Cookie,
            Name = BrowserSessionAuthentication.CookieName,
            Description = "Issued by POST /api/web-session. Browser requests use the same-origin HTTPS route."
        };
        document.Components.SecuritySchemes["BrowserCsrf"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = BrowserSessionAuthentication.CsrfHeader,
            Description = "Session-bound token from browser login or restore. Required for authenticated browser writes."
        };
        return Task.CompletedTask;
    });
    options.AddOperationTransformer((operation, context, _) =>
    {
        if (context.Description.RelativePath == "api/dashboard/summary" &&
            operation.Responses?.TryGetValue("200", out var response) == true && response is OpenApiResponse dashboardResponse)
        {
            dashboardResponse.Headers ??= new Dictionary<string, IOpenApiHeader>();
            dashboardResponse.Headers["Cache-Control"] = new OpenApiHeader
            {
                Description = "private, no-store",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            };
        }

        var browserRoute = context.Description.RelativePath == "api/web-session";
        var isDelete = context.Description.HttpMethod == "DELETE";
        if (browserRoute && context.Description.HttpMethod is "GET" or "DELETE" ||
            !context.Description.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
        {
            var browser = new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("BrowserSession", context.Document)] = []
            };
            if (context.Description.HttpMethod is not ("GET" or "HEAD" or "OPTIONS"))
                browser[new OpenApiSecuritySchemeReference("BrowserCsrf", context.Document)] = [];

            operation.Security = [browser];
            if (!browserRoute)
                operation.Security.Insert(0, new OpenApiSecurityRequirement
                {
                    [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = []
                });
            else if (isDelete)
                operation.Security.Add(new OpenApiSecurityRequirement());
        }
        return Task.CompletedTask;
    });
});
builder.Services.AddInfrastructure(builder.Configuration.GetConnectionString("DefaultConnection"));
builder.Services.AddProfilePictureStorage(builder.Configuration, builder.Environment.ContentRootPath,
    builder.Environment.WebRootPath ?? Path.Combine(builder.Environment.ContentRootPath, "wwwroot"));
builder.Services.AddEmailVerification(builder.Configuration, builder.Environment.IsDevelopment());
builder.Services.AddPaceAuthentication(builder.Configuration);
builder.Services.AddPersistentCredentialCounters(builder.Configuration);
builder.Services.AddScoped<RegistrationService>();
builder.Services.AddHostedService<FinancialNotificationWorker>();
builder.Services.AddHostedService<PushWorker>();
builder.Services.AddDurableEmail(builder.Configuration);
builder.Services.AddPaceRateLimiting(railwayIngress);

var app = builder.Build();

if (railwayIngress)
{
    RailwayIngress.UseRailwayTransport(app);
}
else
{
    app.UseForwardedHeaders();
    if (app.Environment.IsDevelopment())
    {
        app.UseHttpsRedirection();
    }
    else
    {
        app.RequireHttpsExceptHealth();
    }
}

if (DeploymentHosting.ShouldExposeSwagger(app.Environment, app.Configuration))
{
    app.MapOpenApi().AllowAnonymous();
    app.UseSwaggerUI(options =>
    {
        options.DocumentTitle = documentationTitle;
        options.SwaggerEndpoint("/openapi/v1.json", documentationTitle);
    });
}
app.UseRouting();
app.UseCors(DeploymentHosting.CorsPolicy);
if (railwayIngress)
{
    RailwayIngress.UseRailwayRequestBudget(app);
}
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (CredentialBudgetUnavailableException) when (!context.Response.HasStarted)
    {
        context.Response.Headers.RetryAfter = "5";
        await Results.Problem(statusCode: 503, title: "Authentication temporarily unavailable.").ExecuteAsync(context);
    }
    catch (EmailCapacityException) when (!context.Response.HasStarted)
    {
        AbuseProtection.Rejected(context, "delivery-queue");
        await Results.Problem(statusCode: 503, title: "Email service temporarily unavailable.").ExecuteAsync(context);
    }
});
app.MapControllers();
app.MapDeploymentHealth();

await app.RunAsync();
return 0;

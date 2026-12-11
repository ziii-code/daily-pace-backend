using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using Pace.Api;
using Pace.Api.Authentication;
using Pace.Api.Hosting;
using Pace.Application.Accounts;
using Pace.Infrastructure;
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
builder.Services.AddDeploymentHosting(builder.Configuration);

// Add services to the container.

builder.Services.AddControllers().AddJsonOptions(options =>
    options.AllowInputFormatterExceptionMessages = false);
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, _, _) =>
    {
        document.Info.Title = documentationTitle;
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT"
        };
        return Task.CompletedTask;
    });
    options.AddOperationTransformer((operation, context, _) =>
    {
        if (!context.Description.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
        {
            operation.Security = [new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = []
            }];
        }
        return Task.CompletedTask;
    });
});
builder.Services.AddInfrastructure(builder.Configuration.GetConnectionString("DefaultConnection"));
builder.Services.AddLocalProfilePictureStorage(
    Path.Combine(builder.Environment.ContentRootPath, builder.Configuration["FileStorage:RootPath"] ?? "App_Data/uploads"),
    builder.Environment.WebRootPath ?? Path.Combine(builder.Environment.ContentRootPath, "wwwroot"));
builder.Services.AddEmailVerification(builder.Configuration, builder.Environment.IsDevelopment());
builder.Services.AddPaceAuthentication(builder.Configuration);
builder.Services.AddScoped<RegistrationService>();
builder.Services.AddSingleton<VerificationResendQueue>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<VerificationResendQueue>());
builder.Services.AddSingleton<PasswordResetQueue>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<PasswordResetQueue>());
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("email-verification", PerIpLimit);
    options.AddPolicy("session-tokens", PerIpLimit);
    options.AddPolicy("password-reset", PerIpLimit);
    options.AddPolicy("profile-picture", context => RateLimitPartition.GetSlidingWindowLimiter(
        context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown",
        _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 6,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6,
            QueueLimit = 0
        }));

    static RateLimitPartition<string> PerIpLimit(HttpContext context) => RateLimitPartition.GetSlidingWindowLimiter(
        context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown",
        _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6,
            QueueLimit = 0
        });
});

var app = builder.Build();
app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}
else
{
    app.RequireHttpsExceptHealth();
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
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapControllers();
app.MapDeploymentHealth();

await app.RunAsync();
return 0;

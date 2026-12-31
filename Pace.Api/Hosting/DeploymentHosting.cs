using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Pace.Infrastructure.Persistence;

namespace Pace.Api.Hosting;

public static class DeploymentHosting
{
    internal const string CustomOrigin = "https://dailypace.com.ng";
    internal const string VercelOrigin = "https://daily-pace.vercel.app";
    public const string CorsPolicy = "DailyPaceFrontend";
    public const string LivePath = "/health/live";
    public const string ReadyPath = "/health/ready";
    private const string DatabaseTag = "database";

    public static void ConfigurePort(WebApplicationBuilder builder)
    {
        var configuredPort = builder.Configuration["PORT"];
        if (configuredPort is null)
        {
            return;
        }

        if (!int.TryParse(configuredPort, NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
            port is < 1 or > 65535)
        {
            throw new InvalidOperationException("PORT must contain a TCP port from 1 to 65535.");
        }
        builder.WebHost.UseUrls($"http://+:{port}");
    }

    public static void AddDeploymentHosting(this IServiceCollection services, IConfiguration configuration,
        IHostEnvironment environment)
    {
        if (configuration.GetValue<bool>("ForwardedHeaders_Enabled") ||
            configuration.GetValue<bool>("ForwardedHeaders:Enabled") ||
            IsEnabledEnvironmentVariable("ASPNETCORE_FORWARDEDHEADERS_ENABLED") ||
            IsEnabledEnvironmentVariable("DOTNET_FORWARDEDHEADERS_ENABLED"))
        {
            throw new InvalidOperationException("Use the explicit ReverseProxy allowlist instead of automatic forwarded headers.");
        }

        var proxy = ReadProxyOptions(configuration.GetSection("ReverseProxy"));
        if (proxy.ForwardedHeaders != ForwardedHeaders.None)
        {
            services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.KnownProxies.Clear();
                options.KnownIPNetworks.Clear();
                foreach (var address in proxy.KnownProxies) options.KnownProxies.Add(address);
                foreach (var network in proxy.KnownIPNetworks) options.KnownIPNetworks.Add(network);
                options.ForwardedHeaders = proxy.ForwardedHeaders;
                options.ForwardedForHeaderName = proxy.ForwardedForHeaderName;
                options.ForwardLimit = 1;
                options.RequireHeaderSymmetry = true;
            });
        }

        services.AddCors(options => options.AddPolicy(CorsPolicy, policy =>
        {
            policy.WithOrigins(CustomOrigin, VercelOrigin)
                .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
                .WithHeaders("Authorization", "Content-Type");
            if (environment.IsDevelopment() || environment.IsEnvironment("RemoteDevelopment"))
                policy.WithOrigins("http://localhost:5173");
        }));
        services.AddHealthChecks().AddCheck<DatabaseAvailabilityCheck>(
            "mysql", tags: [DatabaseTag], timeout: TimeSpan.FromSeconds(5));
    }

    public static void RequireHttpsExceptHealth(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (!context.Request.IsHttps && !IsHealthProbe(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            await next(context);
        });
        app.UseHsts();
    }

    public static void MapDeploymentHealth(this WebApplication app)
    {
        app.MapHealthChecks(LivePath, new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks(ReadyPath, new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(DatabaseTag)
        }).AllowAnonymous();
    }

    public static bool ShouldExposeSwagger(IHostEnvironment environment, IConfiguration configuration) =>
        (environment.IsDevelopment() || environment.IsEnvironment("RemoteDevelopment")) &&
        (configuration.GetValue<bool?>("Swagger:Enabled") ?? environment.IsDevelopment());

    internal static bool IsHealthProbe(HttpRequest request) =>
        (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) &&
        (request.Path == LivePath || request.Path == ReadyPath);

    private static ForwardedHeadersOptions ReadProxyOptions(IConfigurationSection configuration)
    {
        var options = new ForwardedHeadersOptions();
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var value in Split(configuration["KnownProxies"]))
        {
            if (!IPAddress.TryParse(value, out var address) || address.Equals(IPAddress.Any) ||
                address.Equals(IPAddress.IPv6Any) || (address.IsIPv4MappedToIPv6 && address.MapToIPv4().Equals(IPAddress.Any)))
            {
                throw new InvalidOperationException("ReverseProxy:KnownProxies must contain individual proxy IP addresses.");
            }
            options.KnownProxies.Add(address);
        }
        foreach (var value in Split(configuration["KnownNetworks"]))
        {
            if (!System.Net.IPNetwork.TryParse(value, out var network) || network.PrefixLength == 0 ||
                (network.BaseAddress.IsIPv4MappedToIPv6 && network.PrefixLength <= 96))
            {
                throw new InvalidOperationException("ReverseProxy:KnownNetworks must contain explicit, restricted CIDR ranges.");
            }
            options.KnownIPNetworks.Add(network);
        }

        options.ForwardedForHeaderName = configuration["ClientIpHeader"] switch
        {
            null or "X-Forwarded-For" => "X-Forwarded-For",
            "X-Real-IP" => "X-Real-IP",
            _ => throw new InvalidOperationException("ReverseProxy:ClientIpHeader must be X-Forwarded-For or X-Real-IP.")
        };
        if (options.KnownProxies.Count > 0 || options.KnownIPNetworks.Count > 0)
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        }
        return options;
    }

    private static string[] Split(string? value) =>
        value?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    private static bool IsEnabledEnvironmentVariable(string name) =>
        bool.TryParse(Environment.GetEnvironmentVariable(name), out var enabled) && enabled;
}

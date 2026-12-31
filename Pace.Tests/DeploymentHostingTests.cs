using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pace.Api.Hosting;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class DeploymentHostingTests
{
    [Fact]
    public async Task Only_allowlisted_proxy_can_forward_https_and_client_address()
    {
        await using var app = await StartAsync(configureProxy: true);
        using var client = app.GetTestClient();
        using var trusted = Forwarded("192.0.2.30");
        using var untrusted = Forwarded("192.0.2.31");

        Assert.Equal("https 203.0.113.15", await (await client.SendAsync(trusted)).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(untrusted)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/test")).StatusCode);
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("RemoteDevelopment", true)]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    public async Task Cors_allows_both_frontends_and_limits_localhost_to_development(string environment, bool allowLocalhost)
    {
        await using var app = await StartAsync(configureProxy: false, environment);
        using var client = app.GetTestClient();
        await CheckPreflight("https://dailypace.com.ng", true);
        await CheckPreflight("http://dailypace.com.ng", false);
        await CheckPreflight("https://dailypace.com.ng.attacker.invalid", false);
        await CheckPreflight("https://daily-pace.vercel.app", true);
        await CheckPreflight("http://localhost:5173", allowLocalhost);
        await CheckPreflight("http://localhost:5174", false);
        await CheckPreflight("https://example.invalid", false);

        async Task CheckPreflight(string origin, bool allowed)
        {
            using var request = Preflight(origin);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            if (allowed)
            {
                Assert.Equal(origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
                Assert.Equal(new[] { "GET", "POST", "PUT", "PATCH", "DELETE" }, Values("Access-Control-Allow-Methods"));
                Assert.Equal(new[] { "authorization", "content-type" },
                    Values("Access-Control-Allow-Headers").Select(header => header.ToLowerInvariant()));
            }
            else
            {
                Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
            }

            string[] Values(string name) => response.Headers.GetValues(name)
                .SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries)).ToArray();
        }
    }

    [Fact]
    public async Task Health_remains_available_over_http()
    {
        await using var app = await StartAsync(configureProxy: false);
        using var client = app.GetTestClient();
        var live = await client.GetAsync(DeploymentHosting.LivePath);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("Healthy", await live.Content.ReadAsStringAsync());
        var ready = await client.GetAsync(DeploymentHosting.ReadyPath);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal("Unhealthy", await ready.Content.ReadAsStringAsync());
        using var forwarded = Forwarded("192.0.2.30");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(forwarded)).StatusCode);
    }

    [Fact]
    public void Rejects_unrestricted_proxy_ranges_and_invalid_ports()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["ReverseProxy:KnownNetworks"] = "0.0.0.0/0";
        Assert.Throws<InvalidOperationException>(() => builder.Services.AddDeploymentHosting(builder.Configuration, builder.Environment));
        builder.Configuration["PORT"] = "65536";
        Assert.Throws<InvalidOperationException>(() => DeploymentHosting.ConfigurePort(builder));
    }

    [Theory]
    [InlineData("Production", null, null, "daily-pace-backend-production.up.railway.app;healthcheck.railway.app")]
    [InlineData("RemoteDevelopment", "proxy.example.invalid", null, "daily-pace-backend-production.up.railway.app;healthcheck.railway.app")]
    [InlineData("RemoteDevelopment", null, "192.0.2.30", "daily-pace-backend-production.up.railway.app;healthcheck.railway.app")]
    [InlineData("RemoteDevelopment", null, null, "daily-pace-backend-production.up.railway.app;healthcheck.railway.app;*")]
    [InlineData("RemoteDevelopment", null, null, "daily-pace-backend-production.up.railway.app;healthcheck.railway.app;other.up.railway.app")]
    [InlineData("RemoteDevelopment", null, null, "daily-pace-backend-production.up.railway.app;healthcheck.railway.app;api.dailypace.com.ng.evil.invalid")]
    [InlineData("RemoteDevelopment", null, null, "daily-pace-backend-production.up.railway.app;healthcheck.railway.app;daily-pace-backend-production.up.railway.app")]
    [InlineData("RemoteDevelopment", null, null, "*")]
    public void Railway_mode_rejects_an_incompatible_transport_boundary(string environment, string? tcpProxy,
        string? knownProxy, string allowedHosts)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Configuration["RailwayIngress:Enabled"] = "true";
        builder.Configuration["RAILWAY_ENVIRONMENT_ID"] = Guid.NewGuid().ToString();
        builder.Configuration["RAILWAY_SERVICE_ID"] = Guid.NewGuid().ToString();
        builder.Configuration["RAILWAY_PUBLIC_DOMAIN"] = "daily-pace-backend-production.up.railway.app";
        builder.Configuration["RAILWAY_TCP_PROXY_DOMAIN"] = tcpProxy;
        builder.Configuration["PORT"] = "8080";
        builder.Configuration["AllowedHosts"] = allowedHosts;
        builder.Configuration["ReverseProxy:KnownProxies"] = knownProxy;
        Assert.Throws<InvalidOperationException>(() => RailwayIngress.Configure(builder));
    }

    [Theory]
    [InlineData("Development", null, true)]
    [InlineData("Development", false, false)]
    [InlineData("RemoteDevelopment", null, false)]
    [InlineData("RemoteDevelopment", true, true)]
    [InlineData("Production", true, false)]
    public void Swagger_is_limited_to_explicit_development_environments(string environment, bool? enabled, bool expected)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Configuration["Swagger:Enabled"] = enabled?.ToString();
        Assert.Equal(expected, DeploymentHosting.ShouldExposeSwagger(builder.Environment, builder.Configuration));
    }

    private static async Task<WebApplication> StartAsync(bool configureProxy, string environment = "Production")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Configuration["ReverseProxy:KnownProxies"] = configureProxy ? "192.0.2.30" : null;
        builder.Configuration["ReverseProxy:ClientIpHeader"] = "X-Real-IP";
        builder.Services.AddDbContext<PaceDbContext>(options => options.UseMySQL(
            "Server=127.0.0.1;Port=1;Database=unused;Connection Timeout=1;Pooling=false"));
        builder.Services.AddDeploymentHosting(builder.Configuration, builder.Environment);
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Connection.RemoteIpAddress = context.Request.Headers.TryGetValue("Test-Peer", out var value)
                ? IPAddress.Parse(value.ToString()) : IPAddress.Loopback;
            await next(context);
        });
        app.UseForwardedHeaders();
        app.RequireHttpsExceptHealth();
        app.UseRouting();
        app.UseCors(DeploymentHosting.CorsPolicy);
        app.MapDeploymentHealth();
        app.MapGet("/test", (Microsoft.AspNetCore.Http.HttpContext context) =>
            $"{context.Request.Scheme} {context.Connection.RemoteIpAddress}");
        await app.StartAsync();
        return app;
    }

    private static HttpRequestMessage Forwarded(string peer)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/test");
        request.Headers.Add("Test-Peer", peer);
        request.Headers.Add("X-Real-IP", "203.0.113.15");
        request.Headers.Add("X-Forwarded-Proto", "https");
        return request;
    }

    private static HttpRequestMessage Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "https://localhost/test");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "PUT");
        request.Headers.Add("Access-Control-Request-Headers", "authorization, content-type");
        return request;
    }
}

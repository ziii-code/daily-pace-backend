using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pace.Api.Authentication;
using Pace.Api.Controllers;
using Pace.Application.Accounts;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;
using MySql.Data.MySqlClient;

namespace Pace.Tests;

public sealed class MySqlFinancialCategoryTests
{
    private const string Route = "/api/categories";
    private const string Password = "financial category fixture password";

    [Fact]
    public void Category_trims_and_canonicalizes_and_archive_no_ops_do_not_change_time()
    {
        var now = DateTime.UtcNow;
        var category = new FinancialCategory(Guid.NewGuid(), "  Cinema  ", "expense", "film", "#1e40af", now);
        Assert.Equal("Cinema", category.Name);
        Assert.Equal("CINEMA", category.NormalizedName);
        Assert.Equal("#1E40AF", category.Color);
        category.SetArchived(false, now.AddHours(1));
        Assert.Equal(now, category.UpdatedAt);
        Assert.Throws<ArgumentException>(() => new FinancialCategory(Guid.Empty, "Cinema", "expense", "film", "#1E40AF", now));
    }

    [RegistrationMySqlFact]
    public async Task Categories_are_seeded_private_validated_and_concurrency_safe()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(FinancialCategoriesController).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Configuration["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Jwt:Issuer"] = "category-tests";
        builder.Configuration["Jwt:Audience"] = "category-test-api";
        builder.Services.AddControllers();
        builder.Services.AddInfrastructure(connection.ConnectionString);
        builder.Services.AddSingleton<TimeProvider>(new VerificationTestClock());
        builder.Services.AddScoped<RegistrationService>();
        builder.Services.AddPaceAuthentication(builder.Configuration);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        using var client = app.GetTestClient();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var ids = new List<Guid>();
        try
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Route)).StatusCode);
            var first = await AddAccount();
            var second = await AddAccount();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", first.AccessToken);
            var shared = (await client.GetFromJsonAsync<CategoryResponse[]>(Route))!;
            Assert.Equal(27, shared.Length);
            Assert.Equal(18, shared.Count(item => item.Type == "expense"));
            Assert.Equal(9, shared.Count(item => item.Type == "income"));
            Assert.All(shared, item => Assert.True(item.IsSystem && !item.IsArchived));
            Assert.Equal(shared.Select(item => item.Id), (await client.GetFromJsonAsync<CategoryResponse[]>(Route))!.Select(item => item.Id));
            var food = Assert.Single(shared, item => item.Name == "Food & Dining");
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Route}/{food.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"{Route}/{food.Id}", new { name = "Other", icon = "tag", color = "#1E40AF" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Archive(food.Id)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Restore(food.Id)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await Create(" food & DINING ")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Route}?type=Income")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{Route}?includeArchived=maybe")).StatusCode);
            Assert.All((await client.GetFromJsonAsync<CategoryResponse[]>($"{Route}?type=income"))!,
                item => Assert.Equal("income", item.Type));

            foreach (var invalid in new object[] {
                new { name = "  ", type = "expense", icon = "tag", color = "#1E40AF" },
                new { name = new string('a', 61), type = "expense", icon = "tag", color = "#1E40AF" },
                new { name = "Test", type = "Expense", icon = "tag", color = "#1E40AF" },
                new { name = "Test", type = "expense", icon = "invalid-icon", color = "#1E40AF" },
                new { name = "Test", type = "expense", icon = "tag", color = "#12Z" },
                new { name = "Test", type = "expense", icon = "tag", color = "#1E40AF", userId = ids[1] } })
                Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Route, invalid)).StatusCode);

            var concurrent = await Task.WhenAll(Create("  Movie Night  "), Create("movie NIGHT"));
            var created = Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.Created);
            Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.Conflict);
            var mine = (await created.Content.ReadFromJsonAsync<CategoryResponse>())!;
            Assert.NotNull(created.Headers.Location);
            Assert.Equal(mine.Id, (await client.GetFromJsonAsync<CategoryResponse>($"{Route}/{mine.Id}"))!.Id);
            Assert.Equal(HttpStatusCode.Created, (await Create(mine.Name, "income")).StatusCode);
            var change = await client.PutAsJsonAsync($"{Route}/{mine.Id}", new { name = "  New name  ", icon = "star", color = "#166534" });
            Assert.Equal(HttpStatusCode.OK, change.StatusCode);
            var changed = (await change.Content.ReadFromJsonAsync<CategoryResponse>())!;
            Assert.Equal(("New name", "expense", "star", "#166534"), (changed.Name, changed.Type, changed.Icon, changed.Color));
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Route}/{mine.Id}",
                new { name = "Name", type = "income", icon = "star", color = "#166534" })).StatusCode);

            var archived = (await (await Archive(mine.Id)).Content.ReadFromJsonAsync<CategoryResponse>())!;
            Assert.True(archived.IsArchived);
            Assert.Equal(archived, await (await Archive(mine.Id)).Content.ReadFromJsonAsync<CategoryResponse>());
            Assert.Equal(HttpStatusCode.Conflict, (await Create(" NEW NAME ")).StatusCode);
            Assert.DoesNotContain((await client.GetFromJsonAsync<CategoryResponse[]>(Route))!, item => item.Id == mine.Id);
            Assert.Contains((await client.GetFromJsonAsync<CategoryResponse[]>($"{Route}?includeArchived=true"))!,
                item => item.Id == mine.Id);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Route}/{mine.Id}")).StatusCode);
            var restored = (await (await Restore(mine.Id)).Content.ReadFromJsonAsync<CategoryResponse>())!;
            Assert.False(restored.IsArchived);
            Assert.Equal(restored, await (await Restore(mine.Id)).Content.ReadFromJsonAsync<CategoryResponse>());

            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", second.AccessToken);
            Assert.Equal(HttpStatusCode.Created, (await Create("new name")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Route}/{mine.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"{Route}/{mine.Id}",
                new { name = "Not mine", icon = "tag", color = "#1E40AF" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Archive(mine.Id)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Restore(mine.Id)).StatusCode);
            Assert.DoesNotContain((await client.GetFromJsonAsync<CategoryResponse[]>($"{Route}?includeArchived=true"))!,
                item => item.Id == mine.Id);

            await scope.ServiceProvider.GetRequiredService<SessionService>().LogoutAsync(second.RefreshToken, default);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Create("Revoked")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Route)).StatusCode);
        }
        finally
        {
            foreach (var id in ids)
            {
                await db.FinancialCategories.Where(item => item.UserId == id).ExecuteDeleteAsync();
                await db.Users.Where(item => item.Id == id).ExecuteDeleteAsync();
            }
        }

        Task<HttpResponseMessage> Create(string name, string type = "expense") =>
            client.PostAsJsonAsync(Route, new { name, type, icon = "tag", color = "#1E40AF" });

        Task<HttpResponseMessage> Archive(Guid id) => client.PatchAsync($"{Route}/{id}/archive", null);
        Task<HttpResponseMessage> Restore(Guid id) => client.PatchAsync($"{Route}/{id}/restore", null);

        async Task<TokenResponse> AddAccount()
        {
            var email = $"category-{Guid.NewGuid():N}@example.invalid";
            var result = await scope.ServiceProvider.GetRequiredService<RegistrationService>()
                .RegisterAsync(new RegistrationRequest
                {
                    Email = email, FirstName = "Category", LastName = "Fixture", Password = Password,
                    ConfirmPassword = Password
                });
            var id = result.Account!.Id;
            ids.Add(id);
            var user = await db.Users.SingleAsync(item => item.Id == id);
            user.VerifyEmail(DateTime.UtcNow);
            await db.SaveChangesAsync();
            var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest { Email = email, Password = Password });
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        }
    }
}

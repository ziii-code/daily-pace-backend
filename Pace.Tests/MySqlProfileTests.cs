using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using MySql.Data.MySqlClient;
using Pace.Api.Authentication;
using Pace.Api.Controllers;
using Pace.Application.Accounts;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;

namespace Pace.Tests;

public sealed class MySqlProfileTests
{
    [RegistrationMySqlFact]
    public async Task Profile_update_is_validated_owner_scoped_and_visible_immediately()
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var clock = new VerificationTestClock();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(UserProfileController).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Configuration["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Jwt:Issuer"] = "profile-tests";
        builder.Configuration["Jwt:Audience"] = "profile-test-api";
        builder.Services.AddControllers().AddJsonOptions(options => options.AllowInputFormatterExceptionMessages = false);
        builder.Services.AddInfrastructure(connection.ConnectionString);
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddPaceAuthentication(builder.Configuration);
        await using var api = builder.Build();
        api.UseAuthentication();
        api.UseAuthorization();
        api.MapControllers();
        await api.StartAsync();
        using var client = api.GetTestClient();
        await using var scope = api.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var owner = NewAccount();
        var other = NewAccount();
        const string path = "/api/users/me";
        try
        {
            database.Users.AddRange(owner, other);
            await database.SaveChangesAsync();
            var sessions = scope.ServiceProvider.GetRequiredService<SessionService>();
            var session = await sessions.StartAsync(owner.Id, owner.PasswordHash, null, default);
            var otherSession = await sessions.StartAsync(other.Id, other.PasswordHash, null, default);
            Assert.NotNull(session);
            Assert.NotNull(otherSession);
            var original = await Read(owner.Id);
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.PutAsJsonAsync(path, new { firstName = "X", lastName = "Y" })).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);

            var invalidRequests = new (object Payload, string Field)[]
            {
                (new { lastName = "Name" }, "FirstName"),
                (new { firstName = "Name" }, "LastName"),
                (new { firstName = " ", lastName = "Name" }, "FirstName"),
                (new { firstName = "Name", lastName = " " }, "LastName"),
                (new { firstName = new string('a', 101), lastName = "Name" }, "FirstName"),
                (new { firstName = "Name", lastName = new string('a', 101) }, "LastName"),
                (new { firstName = "Name", lastName = "Name", nickname = new string('a', 31) }, "Nickname")
            };
            foreach (var (payload, field) in invalidRequests)
            {
                var rejected = await client.PutAsJsonAsync(path, payload);
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
                using var problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
                Assert.Contains(problem.RootElement.GetProperty("errors").EnumerateObject(),
                    item => string.Equals(item.Name, field, StringComparison.OrdinalIgnoreCase));
            }

            foreach (var field in new[] { "id", "userId", "email", "normalizedEmail", "passwordHash",
                         "isEmailVerified", "isActive", "createdAt", "updatedAt", "sessions" })
            {
                var payload = new Dictionary<string, object>
                {
                    ["firstName"] = "Forbidden", ["lastName"] = "Change", [field] = other.Id.ToString()
                };
                Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(path, payload)).StatusCode);
            }
            Assert.Equal(owner.UpdatedAt, (await Read(owner.Id)).UpdatedAt);

            clock.Advance(TimeSpan.FromMinutes(1));
            var update = new { firstName = "  Avery  ", lastName = " Starlingwood ", nickname = " Finch " };
            var response = await client.PutAsJsonAsync($"{path}?userId={other.Id}", update);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var profile = await response.Content.ReadFromJsonAsync<AccountProfile>();
            Assert.Equal(new AccountProfile(owner.Id, "Avery", "Starlingwood", "Finch", "Finch", owner.Email, true), profile);
            Assert.Equal(profile, await client.GetFromJsonAsync<AccountProfile>("/api/auth/me"));
            var changed = await Read(owner.Id);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, changed.UpdatedAt);
            Assert.Equal(owner.PasswordHash, changed.PasswordHash);
            Assert.Equal(owner.NormalizedEmail, changed.NormalizedEmail);
            Assert.Equal(original.CreatedAt, changed.CreatedAt);
            Assert.True(changed.IsActive && changed.IsEmailVerified);
            Assert.Equal(other.FirstName, (await Read(other.Id)).FirstName);
            Assert.Equal(other.UpdatedAt, (await Read(other.Id)).UpdatedAt);

            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(path, update)).StatusCode);
            Assert.Equal(changed.UpdatedAt, (await Read(owner.Id)).UpdatedAt);

            foreach (var nickname in new[] { "", "   ", null })
            {
                Assert.Equal(HttpStatusCode.OK,
                    (await client.PutAsJsonAsync(path, new { firstName = "Ada", lastName = "Test", nickname = "Restored" })).StatusCode);
                var cleared = await client.PutAsJsonAsync(path, new { firstName = "Ada", lastName = "Test", nickname });
                Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
                var clearedProfile = await cleared.Content.ReadFromJsonAsync<AccountProfile>();
                Assert.Null(clearedProfile!.Nickname);
                Assert.Equal("Ada", clearedProfile.DisplayName);
                Assert.Equal(clearedProfile, await client.GetFromJsonAsync<AccountProfile>("/api/auth/me"));
            }

            var finalChange = await Read(owner.Id);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, finalChange.UpdatedAt);
            var atLimit = await client.PutAsJsonAsync(path, new
            {
                firstName = $" {new string('A', 100)} ", lastName = new string('B', 100), nickname = new string('C', 30)
            });
            Assert.Equal(HttpStatusCode.OK, atLimit.StatusCode);
            await sessions.LogoutAsync(session.RefreshToken, default);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(path, update)).StatusCode);

            var sid = Guid.Parse(new JsonWebToken(otherSession.AccessToken).GetClaim("sid").Value);
            var expiredAt = clock.GetUtcNow().UtcDateTime.AddSeconds(-1);
            await database.Database.ExecuteSqlInterpolatedAsync($"UPDATE UserSessions SET ExpiresAt = {expiredAt} WHERE Id = {sid}");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherSession.AccessToken);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(path, update)).StatusCode);
        }
        finally
        {
            await database.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM Users WHERE Id IN ({owner.Id}, {other.Id})");
        }

        Task<User> Read(Guid id) => database.Users.AsNoTracking().SingleAsync(user => user.Id == id);

        User NewAccount()
        {
            var user = new User("Original", "Account", null, $"profile-{Guid.NewGuid():N}@example.invalid", "fixture-only-hash");
            user.VerifyEmail(clock.GetUtcNow().UtcDateTime);
            return user;
        }
    }
}

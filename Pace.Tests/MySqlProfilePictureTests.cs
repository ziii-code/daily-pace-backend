using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using MySql.Data.MySqlClient;
using Pace.Api.Authentication;
using Pace.Api.Controllers;
using Pace.Application.Accounts;
using Pace.Application.Storage;
using Pace.Domain.Entities;
using Pace.Infrastructure;
using Pace.Infrastructure.Persistence;
using Pace.Infrastructure.Storage;
using SkiaSharp;

namespace Pace.Tests;

public sealed class MySqlProfilePictureTests
{
    private const string Route = AccountProfile.PictureUrl;

    [RegistrationMySqlFact]
    public Task Upload_normalizes_images_and_keeps_pictures_private() => RunAsync(async fixture =>
    {
        using var unauthenticated = fixture.Api.GetTestClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthenticated.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Upload(unauthenticated, Image())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await unauthenticated.DeleteAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Owner.GetAsync(Route)).StatusCode);

        using var missing = new MultipartFormDataContent();
        missing.Add(new StringContent("unused"), "other");
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Owner.PostAsync(Route, missing)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Upload(fixture.Owner, [])).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await fixture.Upload(fixture.Owner, "plain text"u8.ToArray())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.Upload(fixture.Owner, [0xff, 0xd8, 0x01])).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            (await fixture.Upload(fixture.Owner, new byte[ProfilePictureService.MaxUploadBytes + 1])).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await fixture.Upload(fixture.Owner, Image(width: 4097))).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await fixture.Upload(fixture.Owner, AnimatedWebp())).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await fixture.Upload(fixture.Owner, AnimatedPng())).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await fixture.Upload(fixture.Owner, "GIF89a"u8.ToArray())).StatusCode);

        var jpeg = WithJpegOrientation(Image(SKEncodedImageFormat.Jpeg, 900, 450), 6);
        var uploaded = await fixture.Upload(fixture.Owner, jpeg, "../../untrusted.txt", "application/octet-stream");
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        var profile = await uploaded.Content.ReadFromJsonAsync<AccountProfile>();
        Assert.Equal(Route, profile?.ProfilePictureUrl);
        Assert.Equal(profile, await fixture.Owner.GetFromJsonAsync<AccountProfile>("/api/auth/me"));

        var downloaded = await fixture.Owner.GetAsync(Route);
        Assert.Equal(HttpStatusCode.OK, downloaded.StatusCode);
        Assert.Equal("image/png", downloaded.Content.Headers.ContentType?.MediaType);
        Assert.True(downloaded.Headers.CacheControl?.NoStore);
        var bytes = await downloaded.Content.ReadAsByteArrayAsync();
        Assert.False(bytes.AsSpan().IndexOf("eXIf"u8) >= 0);
        using var normalized = SKBitmap.Decode(bytes);
        Assert.Equal(256, normalized.Width);
        Assert.Equal(512, normalized.Height);
        Assert.True(normalized.GetPixel(128, 25).Red > normalized.GetPixel(128, 25).Blue);
        Assert.True(normalized.GetPixel(128, 480).Blue > normalized.GetPixel(128, 480).Red);

        var update = await fixture.Owner.PutAsJsonAsync("/api/users/me", new { firstName = "Changed", lastName = "Picture" });
        Assert.Equal(Route, (await update.Content.ReadFromJsonAsync<AccountProfile>())?.ProfilePictureUrl);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Other.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Other.DeleteAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fixture.Owner.GetAsync(Route)).StatusCode);

        var png = Image();
        byte[] taggedPng = [.. png[..33], .. PngChunk("tEXt"u8, "Comment\0private test metadata"u8), .. png[33..]];
        Assert.Equal(HttpStatusCode.OK, (await fixture.Upload(fixture.Owner, taggedPng)).StatusCode);
        Assert.False((await fixture.Owner.GetByteArrayAsync(Route)).AsSpan().IndexOf("private test metadata"u8) >= 0);
        var webp = await fixture.Upload(fixture.Owner, Image(SKEncodedImageFormat.Webp));
        Assert.Equal(HttpStatusCode.OK, webp.StatusCode);
        Assert.Single(Directory.GetFiles(fixture.Root));
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Owner.DeleteAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await fixture.Owner.DeleteAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.Owner.GetAsync(Route)).StatusCode);
        Assert.Null((await fixture.Owner.GetFromJsonAsync<AccountProfile>("/api/auth/me"))?.ProfilePictureUrl);
        Assert.Empty(Directory.GetFiles(fixture.Root));

        await fixture.Sessions.LogoutAsync(fixture.OwnerTokens.RefreshToken, default);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Owner.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Upload(fixture.Owner, Image())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.Owner.DeleteAsync(Route)).StatusCode);
    });

    [RegistrationMySqlFact]
    public Task Failures_preserve_the_previous_image_and_concurrent_writes_leave_only_the_active_file() =>
        RunAsync(async fixture =>
        {
            Assert.Equal(HttpStatusCode.OK, (await fixture.Upload(fixture.Owner, Image())).StatusCode);
            var previous = await fixture.Owner.GetByteArrayAsync(Route);
            fixture.Storage.FailSave = true;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await fixture.Upload(fixture.Owner, Image(width: 91))).StatusCode);
            fixture.Storage.FailSave = false;
            Assert.Equal(previous, await fixture.Owner.GetByteArrayAsync(Route));
            Assert.Single(Directory.GetFiles(fixture.Root));

            fixture.Fault.FailNext = true;
            Assert.Equal(HttpStatusCode.InternalServerError, (await fixture.Upload(fixture.Owner, Image(width: 92))).StatusCode);
            Assert.Equal(previous, await fixture.Owner.GetByteArrayAsync(Route));
            Assert.Single(Directory.GetFiles(fixture.Root));

            // A failed unlink leaves an inaccessible orphan. It does not roll back a committed replacement.
            fixture.Storage.FailDelete = true;
            Assert.Equal(HttpStatusCode.OK, (await fixture.Upload(fixture.Owner, Image(width: 93))).StatusCode);
            Assert.Equal(2, Directory.GetFiles(fixture.Root).Length);
            var replacement = await fixture.Owner.GetByteArrayAsync(Route);
            Assert.False(previous.SequenceEqual(replacement));
            fixture.Storage.FailDelete = false;
            var current = await fixture.Database.Users.Where(user => user.Id == fixture.OwnerId)
                .Select(user => user.ProfilePictureId).SingleAsync();
            foreach (var path in Directory.GetFiles(fixture.Root).Where(path => Path.GetFileName(path) != current?.ToString("N")))
                File.Delete(path);

            var operations = await Task.WhenAll(fixture.Upload(fixture.Owner, Image(width: 94)),
                fixture.Upload(fixture.Owner, Image(width: 95)), fixture.Owner.DeleteAsync(Route));
            Assert.Equal(HttpStatusCode.OK, operations[0].StatusCode);
            Assert.Equal(HttpStatusCode.OK, operations[1].StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, operations[2].StatusCode);
            var final = await fixture.Owner.GetAsync(Route);
            Assert.True(final.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound);
            Assert.Equal(final.StatusCode == HttpStatusCode.OK ? 1 : 0, Directory.GetFiles(fixture.Root).Length);
        });

    [Fact]
    public async Task Local_storage_uses_unique_keys_and_supports_open_readers_during_deletion()
    {
        var root = Path.Combine(Path.GetTempPath(), "pace-storage-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new LocalFileStorage(root);
            var key = Guid.NewGuid();
            using var data = new MemoryStream([1, 2, 3]);
            await storage.SaveAsync(key, data, default);
            await Assert.ThrowsAsync<FileStorageException>(() => storage.SaveAsync(key, data, default));
            await using var reader = await storage.OpenReadAsync(key, default);
            Assert.NotNull(reader);
            await storage.DeleteAsync(key, default);
            Assert.Equal(1, reader.ReadByte());
            Assert.Null(await storage.OpenReadAsync(key, default));
            await storage.DeleteAsync(key, default);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static byte[] Image(SKEncodedImageFormat format = SKEncodedImageFormat.Png, int width = 80, int height = 40)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        surface.Canvas.Clear(SKColors.Blue);
        using var paint = new SKPaint { Color = SKColors.Red };
        surface.Canvas.DrawRect(0, 0, width / 2, height, paint);
        using var image = surface.Snapshot();
        using var data = image.Encode(format, 95);
        return data.ToArray();
    }

    private static byte[] WithJpegOrientation(byte[] jpeg, byte orientation)
    {
        byte[] exif = [0xff, 0xe1, 0, 34, 69, 120, 105, 102, 0, 0,
            73, 73, 42, 0, 8, 0, 0, 0, 1, 0, 18, 1, 3, 0, 1, 0, 0, 0, orientation, 0, 0, 0, 0, 0, 0, 0];
        return [.. jpeg[..2], .. exif, .. jpeg[2..]];
    }

    private static byte[] AnimatedWebp() =>
        [.. "RIFF"u8, 22, 0, 0, 0, .. "WEBPVP8X"u8, 10, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 1, 0, 0];

    private static byte[] AnimatedPng()
    {
        var png = Image();
        byte[] control = [0, 0, 0, 1, 0, 0, 0, 0];
        byte[] frame = [0, 0, 0, 0, 0, 0, 0, 80, 0, 0, 0, 40, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 10, 0, 0];
        return [.. png[..33], .. PngChunk("acTL"u8, control), .. PngChunk("fcTL"u8, frame), .. png[33..]];
    }

    private static byte[] PngChunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var chunk = new byte[data.Length + 12];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)data.Length);
        type.CopyTo(chunk.AsSpan(4));
        data.CopyTo(chunk.AsSpan(8));
        var crc = uint.MaxValue;
        foreach (var value in chunk.AsSpan(4, data.Length + 4))
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
        }
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(data.Length + 8), ~crc);
        return chunk;
    }

    private static async Task RunAsync(Func<Fixture, Task> test)
    {
        var connection = new MySqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable(RegistrationMySqlFactAttribute.ConnectionVariable));
        Assert.True(connection.Server is "127.0.0.1" or "::1" &&
            connection.ConnectionProtocol == MySqlConnectionProtocol.Tcp && connection.Database == "pace_registration_test");
        var root = Path.Combine(Path.GetTempPath(), "pace-pictures-" + Guid.NewGuid().ToString("N"));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ProfilePictureController).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Configuration["Jwt:SigningKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        builder.Configuration["Jwt:Issuer"] = "picture-tests";
        builder.Configuration["Jwt:Audience"] = "picture-test-api";
        builder.Services.AddControllers();
        builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("profile-picture", limiter =>
        {
            limiter.PermitLimit = 100;
            limiter.Window = TimeSpan.FromMinutes(1);
        }));
        builder.Services.AddInfrastructure(connection.ConnectionString);
        builder.Services.AddLocalProfilePictureStorage(root, Path.Combine(root, "public"));
        var storage = new FaultStorage(new LocalFileStorage(root));
        var fault = new PictureCommitFault();
        builder.Services.AddSingleton<IFileStorage>(storage);
        builder.Services.AddDbContext<PaceDbContext>(options => options.AddInterceptors(fault));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddPaceAuthentication(builder.Configuration);
        await using var api = builder.Build();
        api.Use(async (context, next) =>
        {
            try { await next(context); }
            catch (DbUpdateException) { context.Response.StatusCode = StatusCodes.Status500InternalServerError; }
        });
        api.UseAuthentication();
        api.UseAuthorization();
        api.UseRateLimiter();
        api.MapControllers();
        await api.StartAsync();
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PaceDbContext>();
        var sessions = scope.ServiceProvider.GetRequiredService<SessionService>();
        var owner = NewUser();
        var other = NewUser();
        try
        {
            db.Users.AddRange(owner, other);
            await db.SaveChangesAsync();
            var ownerTokens = await sessions.StartAsync(owner.Id, owner.PasswordHash, null, default);
            var otherTokens = await sessions.StartAsync(other.Id, other.PasswordHash, null, default);
            Assert.NotNull(ownerTokens);
            Assert.NotNull(otherTokens);
            using var ownerClient = api.GetTestClient();
            using var otherClient = api.GetTestClient();
            ownerClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ownerTokens.AccessToken);
            otherClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherTokens.AccessToken);
            await test(new Fixture(api, ownerClient, otherClient, owner.Id, ownerTokens, db, sessions, root, storage, fault));
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM Users WHERE Id IN ({owner.Id}, {other.Id})");
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }

        static User NewUser()
        {
            var user = new User("Picture", "Test", null, $"picture-{Guid.NewGuid():N}@example.invalid", "fixture-hash");
            user.VerifyEmail(DateTime.UtcNow);
            return user;
        }
    }

    private sealed record Fixture(WebApplication Api, HttpClient Owner, HttpClient Other, Guid OwnerId,
        TokenResponse OwnerTokens, PaceDbContext Database, SessionService Sessions, string Root,
        FaultStorage Storage, PictureCommitFault Fault)
    {
        public async Task<HttpResponseMessage> Upload(HttpClient client, byte[] bytes,
            string fileName = "picture.png", string contentType = "image/png")
        {
            using var multipart = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            multipart.Add(file, "file", fileName);
            return await client.PostAsync(Route, multipart);
        }
    }

    private sealed class FaultStorage(IFileStorage storage) : IFileStorage
    {
        public bool FailSave { get; set; }
        public bool FailDelete { get; set; }
        public Task SaveAsync(Guid id, Stream content, CancellationToken cancellationToken) =>
            FailSave ? throw new FileStorageException() : storage.SaveAsync(id, content, cancellationToken);
        public Task<Stream?> OpenReadAsync(Guid id, CancellationToken cancellationToken) =>
            storage.OpenReadAsync(id, cancellationToken);
        public Task DeleteAsync(Guid id, CancellationToken cancellationToken) =>
            FailDelete ? throw new FileStorageException() : storage.DeleteAsync(id, cancellationToken);
    }

    private sealed class PictureCommitFault : SaveChangesInterceptor
    {
        public bool FailNext { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (FailNext && eventData.Context!.ChangeTracker.Entries<User>()
                .Any(entry => entry.Property(user => user.ProfilePictureId).IsModified))
            {
                FailNext = false;
                throw new DbUpdateException("Simulated picture write failure.");
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}

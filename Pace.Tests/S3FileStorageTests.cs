using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pace.Application.Storage;
using Pace.Infrastructure.Storage;

namespace Pace.Tests;

public sealed class S3FileStorageTests
{
    [Theory]
    [InlineData(false, "pictures.storage.example.invalid", "/profile-pictures/")]
    [InlineData(true, "storage.example.invalid", "/pictures/profile-pictures/")]
    public async Task Upload_read_and_delete_use_signed_private_requests(bool pathStyle, string host, string prefix)
    {
        var id = Guid.NewGuid();
        byte[] contents = [1, 2, 3];
        var transport = new StubTransport(
            () => new(HttpStatusCode.OK),
            () => new(HttpStatusCode.OK) { Content = new ByteArrayContent(contents) },
            () => new(HttpStatusCode.NoContent));
        using var provider = Services(transport, pathStyle);
        var storage = provider.GetRequiredService<IFileStorage>();
        using var input = new MemoryStream(contents);
        await storage.SaveAsync(id, input, default);
        Assert.True(input.CanRead);
        await using var result = await storage.OpenReadAsync(id, default);
        Assert.NotNull(result);
        using var buffer = new MemoryStream();
        await result.CopyToAsync(buffer);
        Assert.Equal(contents, buffer.ToArray());
        await storage.DeleteAsync(id, default);

        Assert.Equal(new[] { HttpMethod.Put, HttpMethod.Get, HttpMethod.Delete }, transport.Requests.Select(r => r.Method));
        Assert.All(transport.Requests, request =>
        {
            Assert.Equal("https", request.Uri.Scheme);
            Assert.Equal(host, request.Uri.Host);
            Assert.Equal(prefix + id.ToString("N"), request.Uri.AbsolutePath);
            Assert.True(request.Signed);
            Assert.False(request.HasAcl);
        });
        Assert.Equal("*", transport.Requests[0].IfNoneMatch);
        Assert.Equal("image/png", transport.Requests[0].ContentType);
    }

    [Fact]
    public async Task Distinguishes_missing_object_from_bucket_and_transfer_failures()
    {
        var transport = new StubTransport(
            () => Error(HttpStatusCode.NotFound, "NoSuchKey"),
            () => Error(HttpStatusCode.NotFound, "NoSuchBucket"),
            () => Error(HttpStatusCode.Forbidden, "AccessDenied"),
            () => Error(HttpStatusCode.PreconditionFailed, "PreconditionFailed"),
            () => new(HttpStatusCode.OK) { Content = new ByteArrayContent([]) },
            () =>
            {
                var content = new ByteArrayContent([1]);
                content.Headers.ContentLength = 3;
                return new(HttpStatusCode.OK) { Content = content };
            },
            () => Error(HttpStatusCode.NotFound, "NoSuchKey"));
        using var provider = Services(transport, pathStyle: false);
        var storage = provider.GetRequiredService<IFileStorage>();
        var id = Guid.NewGuid();
        Assert.Null(await storage.OpenReadAsync(id, default));
        var error = await Assert.ThrowsAsync<FileStorageException>(() => storage.OpenReadAsync(id, default));
        Assert.Null(error.InnerException);
        await Assert.ThrowsAsync<FileStorageException>(() => storage.DeleteAsync(id, default));
        using var input = new MemoryStream([1]);
        await Assert.ThrowsAsync<FileStorageException>(() => storage.SaveAsync(id, input, default));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.OpenReadAsync(id, default));
        await Assert.ThrowsAsync<FileStorageException>(() => storage.OpenReadAsync(id, default));
        await storage.DeleteAsync(id, default);
        await Assert.ThrowsAsync<FileStorageException>(() => storage.OpenReadAsync(Guid.Empty, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => storage.DeleteAsync(id, new CancellationToken(true)));
        Assert.Equal(7, transport.Requests.Count);
    }

    [Theory]
    [InlineData("Endpoint", "http://storage.example.invalid")]
    [InlineData("Endpoint", "https://example.invalid/bucket")]
    [InlineData("Endpoint", "https://example.invalid/?secret=placeholder")]
    [InlineData("BucketName", "wrong/bucket")]
    [InlineData("BucketName", "dotted.bucket")]
    [InlineData("Region", null)]
    [InlineData("AccessKeyId", null)]
    [InlineData("SecretAccessKey", " ")]
    [InlineData("ForcePathStyle", "maybe")]
    public void Rejects_invalid_configuration_without_echoing_values(string key, string? value)
    {
        var entries = Settings(false);
        entries["FileStorage:S3:" + key] = value;
        var error = Assert.Throws<InvalidOperationException>(() => Configure(entries));
        Assert.Contains("FileStorage:S3:" + key, error.Message);
        Assert.DoesNotContain("placeholder", error.Message);
    }

    [Fact]
    public void Default_is_local_and_unknown_provider_fails_startup()
    {
        using var local = Configure([]).BuildServiceProvider();
        Assert.IsType<LocalFileStorage>(local.GetRequiredService<IFileStorage>());
        Assert.Throws<InvalidOperationException>(() => Configure(new() { ["FileStorage:Provider"] = "unknown" }));
    }

    [Fact]
    public void Registers_railway_endpoint_and_signing_region_without_contacting_bucket()
    {
        using var provider = Configure(Settings(false)).BuildServiceProvider();
        var client = provider.GetRequiredService<IAmazonS3>();
        var config = Assert.IsType<AmazonS3Config>(client.Config);
        Assert.Equal("https://storage.example.invalid", config.ServiceURL.TrimEnd('/'));
        Assert.Equal("auto", config.AuthenticationRegion);
        Assert.False(config.ForcePathStyle);
        Assert.Equal("S3FileStorage", provider.GetRequiredService<IFileStorage>().GetType().Name);
    }

    private static ServiceProvider Services(StubTransport transport, bool pathStyle)
    {
        var services = Configure(Settings(pathStyle));
        services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client("demo-access", "demo-secret", new AmazonS3Config
        {
            ServiceURL = "https://storage.example.invalid",
            AuthenticationRegion = "auto",
            ForcePathStyle = pathStyle,
            HttpClientFactory = new StubHttpClientFactory(transport),
            MaxErrorRetry = 0
        }));
        return services.BuildServiceProvider();
    }

    private static ServiceCollection Configure(Dictionary<string, string?> settings)
    {
        var services = new ServiceCollection();
        var root = Path.Combine(Path.GetTempPath(), "pace-storage-test");
        services.AddProfilePictureStorage(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            root, Path.Combine(root, "public"));
        return services;
    }

    private static Dictionary<string, string?> Settings(bool pathStyle) => new()
    {
        ["FileStorage:Provider"] = "S3",
        ["FileStorage:S3:Endpoint"] = "https://storage.example.invalid",
        ["FileStorage:S3:BucketName"] = "pictures",
        ["FileStorage:S3:Region"] = "auto",
        ["FileStorage:S3:AccessKeyId"] = "demo-access",
        ["FileStorage:S3:SecretAccessKey"] = "demo-secret",
        ["FileStorage:S3:ForcePathStyle"] = pathStyle ? "true" : "false"
    };

    private static HttpResponseMessage Error(HttpStatusCode status, string code) => new(status)
    {
        Content = new StringContent($"<Error><Code>{code}</Code><Message>internal details</Message></Error>",
            System.Text.Encoding.UTF8, "application/xml")
    };

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => new(handler, disposeHandler: false);
    }

    private sealed class StubTransport(params Func<HttpResponseMessage>[] responses) : HttpMessageHandler
    {
        public List<Request> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var next = responses[Requests.Count];
            var signed = request.Headers.TryGetValues("Authorization", out var authorization) &&
                authorization.Any(value => value.StartsWith("AWS4-HMAC-SHA256 ", StringComparison.Ordinal) &&
                    value.Contains("/auto/s3/aws4_request", StringComparison.Ordinal));
            Requests.Add(new(request.Method, request.RequestUri!,
                signed, request.Headers.Contains("x-amz-acl"),
                request.Headers.IfNoneMatch.FirstOrDefault()?.ToString(), request.Content?.Headers.ContentType?.MediaType));
            return Task.FromResult(next());
        }
    }

    private sealed record Request(HttpMethod Method, Uri Uri, bool Signed, bool HasAcl, string? IfNoneMatch, string? ContentType);
}

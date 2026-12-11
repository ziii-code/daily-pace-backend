using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pace.Application.Accounts;
using Pace.Application.Storage;

namespace Pace.Infrastructure.Storage;

public static class ProfilePictureStorageSetup
{
    public static IServiceCollection AddProfilePictureStorage(this IServiceCollection services,
        IConfiguration configuration, string contentRoot, string webRoot)
    {
        switch (configuration["FileStorage:Provider"] ?? "Local")
        {
            case "Local":
                return services.AddLocalProfilePictureStorage(
                    Path.Combine(contentRoot, configuration["FileStorage:RootPath"] ?? "App_Data/uploads"), webRoot);
            case "S3":
                var settings = configuration.GetSection("FileStorage:S3");
                var endpoint = Required(settings, "Endpoint");
                if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                    uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/" ||
                    uri.Query.Length != 0 || uri.Fragment.Length != 0)
                {
                    throw Invalid("Endpoint", "an HTTPS base URL without credentials, a path, query, or fragment");
                }

                var pathStyleSetting = settings["ForcePathStyle"];
                bool pathStyle = false;
                if (pathStyleSetting is not null && !bool.TryParse(pathStyleSetting, out pathStyle))
                {
                    throw Invalid("ForcePathStyle", "true or false");
                }

                var bucket = Required(settings, "BucketName");
                if (bucket.Length is < 3 or > 63 || IPAddress.TryParse(bucket, out _) ||
                    bucket.Split('.').Any(label => label.Length == 0 || label.StartsWith('-') || label.EndsWith('-') ||
                        label.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-')) ||
                    (!pathStyle && bucket.Contains('.')))
                {
                    throw Invalid("BucketName", "an S3 bucket name (dotted names require path-style addressing)");
                }

                var region = Required(settings, "Region");
                if (region.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-'))
                {
                    throw Invalid("Region", "an S3 signing region such as auto");
                }
                var credentials = new BasicAWSCredentials(Required(settings, "AccessKeyId"), Required(settings, "SecretAccessKey"));
                services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client(credentials, new AmazonS3Config
                {
                    ServiceURL = uri.GetLeftPart(UriPartial.Authority),
                    AuthenticationRegion = region,
                    ForcePathStyle = pathStyle,
                    DisableLogging = true,
                    RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                    ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
                }));
                services.AddSingleton<IFileStorage>(provider => new S3FileStorage(provider.GetRequiredService<IAmazonS3>(), bucket));
                return AddPictureServices(services);
            default:
                throw new InvalidOperationException("FileStorage:Provider must be Local or S3.");
        }
    }

    public static IServiceCollection AddLocalProfilePictureStorage(this IServiceCollection services,
        string root, string webRoot)
    {
        try
        {
            var relative = Path.GetRelativePath(webRoot, root);
            if (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("File storage must be outside the public webroot.");
            }

            services.AddSingleton<IFileStorage>(new LocalFileStorage(root));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            throw new InvalidOperationException("The file storage directory configuration is invalid.");
        }

        return AddPictureServices(services);
    }

    private static IServiceCollection AddPictureServices(IServiceCollection services)
    {
        services.AddSingleton<IProfilePictureProcessor, ProfilePictureProcessor>();
        services.AddSingleton<IProfilePictureCleanupLog, CleanupLogger>();
        services.AddScoped<ProfilePictureService>();
        return services;
    }

    private static string Required(IConfiguration settings, string name) =>
        settings[name] is { Length: > 0 } value && !value.Any(char.IsWhiteSpace) && !value.Any(char.IsControl)
            ? value
            : throw Invalid(name, "a nonempty value without whitespace");

    private static InvalidOperationException Invalid(string name, string expected) =>
        new($"FileStorage:S3:{name} must contain {expected}.");

    private sealed class CleanupLogger(ILogger<CleanupLogger> logger) : IProfilePictureCleanupLog
    {
        public void Deferred() => logger.LogWarning("A profile picture file could not be safely cleaned up.");
    }
}

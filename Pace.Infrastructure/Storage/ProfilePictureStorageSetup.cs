using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pace.Application.Accounts;
using Pace.Application.Storage;

namespace Pace.Infrastructure.Storage;

public static class ProfilePictureStorageSetup
{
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

        services.AddSingleton<IProfilePictureProcessor, ProfilePictureProcessor>();
        services.AddSingleton<IProfilePictureCleanupLog, CleanupLogger>();
        services.AddScoped<ProfilePictureService>();
        return services;
    }

    private sealed class CleanupLogger(ILogger<CleanupLogger> logger) : IProfilePictureCleanupLog
    {
        public void Deferred() => logger.LogWarning("A profile picture file could not be safely cleaned up.");
    }
}

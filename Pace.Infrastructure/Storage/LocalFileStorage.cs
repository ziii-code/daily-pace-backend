using Pace.Application.Storage;

namespace Pace.Infrastructure.Storage;

public sealed class LocalFileStorage(string root) : IFileStorage
{
    private readonly string directory = Path.GetFullPath(root);

    public async Task SaveAsync(Guid id, Stream content, CancellationToken cancellationToken)
    {
        var path = GetPath(id);
        var created = false;
        try
        {
            RejectDirectoryLinks(allowMissing: true);
            Directory.CreateDirectory(directory);
            RejectDirectoryLinks();
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous);
            created = true;
            await content.CopyToAsync(file, cancellationToken);
            await file.FlushAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (created)
            {
                try { File.Delete(path); }
                catch (Exception cleanupFailure) when (cleanupFailure is IOException or UnauthorizedAccessException) { }
            }

            if (exception is OperationCanceledException)
            {
                throw;
            }
            throw new FileStorageException();
        }
    }

    public Task<Stream?> OpenReadAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(id);
        try
        {
            RejectDirectoryLinks();
            RejectLink(path);
            return Task.FromResult<Stream?>(new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult<Stream?>(null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new FileStorageException();
        }
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetPath(id);
        try
        {
            RejectDirectoryLinks();
            RejectLink(path);
            File.Delete(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new FileStorageException();
        }
        return Task.CompletedTask;
    }

    private string GetPath(Guid id) => id == Guid.Empty
        ? throw new FileStorageException() : Path.Combine(directory, id.ToString("N"));

    private void RejectDirectoryLinks(bool allowMissing = false)
    {
        for (var level = new DirectoryInfo(directory); level is not null; level = level.Parent)
        {
            try { RejectLink(level.FullName); }
            catch (Exception exception) when (allowMissing && exception is (FileNotFoundException or DirectoryNotFoundException)) { }
        }
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new FileStorageException();
        }
    }
}

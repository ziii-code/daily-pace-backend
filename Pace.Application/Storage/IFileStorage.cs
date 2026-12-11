namespace Pace.Application.Storage;

public interface IFileStorage
{
    Task SaveAsync(Guid id, Stream content, CancellationToken cancellationToken);
    Task<Stream?> OpenReadAsync(Guid id, CancellationToken cancellationToken);
    Task DeleteAsync(Guid id, CancellationToken cancellationToken);
}

public sealed class FileStorageException()
    : IOException("The file storage operation could not be completed.");

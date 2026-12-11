using Pace.Application.Storage;

namespace Pace.Application.Accounts;

public enum PictureStatus { Success, Unauthorized, Missing, Invalid, TooLarge, Unsupported, Busy }

public sealed record ProcessedPicture(PictureStatus Status, byte[]? Content = null);

public interface IProfilePictureProcessor
{
    Task<ProcessedPicture> ProcessAsync(Stream source, CancellationToken cancellationToken);
}

public interface IProfilePictureCleanupLog
{
    void Deferred();
}

public sealed record PictureResult(PictureStatus Status, AccountProfile? Profile = null, Stream? Content = null);

public sealed class ProfilePictureService(ICurrentUser current, ISessionStore sessions, IFileStorage files,
    IProfilePictureProcessor processor, IProfilePictureCleanupLog cleanupLog, TimeProvider clock)
{
    public const int MaxUploadBytes = 5 * 1024 * 1024;
    public const string ContentType = "image/png";

    public async Task<PictureResult> UploadAsync(Stream source, CancellationToken cancellationToken)
    {
        if (current.UserId is not { } userId || current.SessionId is not { } sessionId)
        {
            return new(PictureStatus.Unauthorized);
        }

        var image = await processor.ProcessAsync(source, cancellationToken);
        if (image.Status != PictureStatus.Success)
        {
            return new(image.Status);
        }

        var id = Guid.NewGuid();
        using var content = new MemoryStream(image.Content!, writable: false);
        await files.SaveAsync(id, content, cancellationToken);
        PictureChange? change;
        try
        {
            change = await SetPictureAsync(userId, sessionId, id, cancellationToken);
        }
        catch
        {
            await DeleteIfUnreferencedAsync(userId, id);
            throw;
        }

        await DeleteBestEffortAsync(change is null ? id : change.PreviousId);
        return change is null ? new(PictureStatus.Unauthorized) : new(PictureStatus.Success, change.Profile);
    }

    public async Task<PictureResult> ReadAsync(CancellationToken cancellationToken)
    {
        if (current.UserId is not { } userId || current.SessionId is not { } sessionId)
        {
            return new(PictureStatus.Unauthorized);
        }

        Stream? opened = null;
        try
        {
            var result = await sessions.WithAccountLockAsync<PictureResult>(userId, async user =>
            {
                if (await sessions.FindEligibleProfileAsync(userId, sessionId, clock.GetUtcNow().UtcDateTime,
                    cancellationToken) is null)
                {
                    return null;
                }

                if (user.ProfilePictureId is { } id)
                {
                    opened = await files.OpenReadAsync(id, cancellationToken);
                }
                return opened is null ? new(PictureStatus.Missing) : new(PictureStatus.Success, Content: opened);
            }, cancellationToken);
            return result ?? new(PictureStatus.Unauthorized);
        }
        catch
        {
            if (opened is not null)
            {
                await opened.DisposeAsync();
            }
            throw;
        }
    }

    public async Task<PictureStatus> DeleteAsync(CancellationToken cancellationToken)
    {
        if (current.UserId is not { } userId || current.SessionId is not { } sessionId)
        {
            return PictureStatus.Unauthorized;
        }

        var change = await SetPictureAsync(userId, sessionId, null, cancellationToken);
        await DeleteBestEffortAsync(change?.PreviousId);
        return change is null ? PictureStatus.Unauthorized : PictureStatus.Success;
    }

    private Task<PictureChange?> SetPictureAsync(Guid userId, Guid sessionId, Guid? id,
        CancellationToken cancellationToken) =>
        sessions.WithAccountLockAsync<PictureChange>(userId, async user =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var profile = await sessions.FindEligibleProfileAsync(userId, sessionId, now, cancellationToken);
            if (profile is null)
            {
                return null;
            }

            var previous = user.ProfilePictureId;
            user.SetProfilePicture(id, now);
            return new PictureChange(previous, profile with { ProfilePictureUrl = id is null ? null : AccountProfile.PictureUrl });
        }, cancellationToken);

    private async Task DeleteIfUnreferencedAsync(Guid userId, Guid id)
    {
        try
        {
            // A commit can succeed despite a lost response. Verify the pointer before deleting.
            var referenced = await sessions.WithAccountLockAsync<ReferenceCheck>(userId,
                user => Task.FromResult<ReferenceCheck?>(new(user.ProfilePictureId == id)), CancellationToken.None);
            if (referenced?.IsReferenced != true)
            {
                await DeleteBestEffortAsync(id);
            }
        }
        catch
        {
            cleanupLog.Deferred();
        }
    }

    private async Task DeleteBestEffortAsync(Guid? id)
    {
        if (id is not { } key)
        {
            return;
        }

        try
        {
            await files.DeleteAsync(key, CancellationToken.None);
        }
        catch (FileStorageException)
        {
            cleanupLog.Deferred();
        }
    }

    private sealed record PictureChange(Guid? PreviousId, AccountProfile Profile);
    private sealed record ReferenceCheck(bool IsReferenced);
}

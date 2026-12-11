using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Pace.Application.Accounts;
using Pace.Application.Storage;

namespace Pace.Infrastructure.Storage;

internal sealed class S3FileStorage(IAmazonS3 client, string bucket) : IFileStorage
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(10);

    public async Task SaveAsync(Guid id, Stream content, CancellationToken cancellationToken)
    {
        var request = new PutObjectRequest
        {
            BucketName = bucket,
            Key = Key(id),
            ContentType = ProfilePictureService.ContentType,
            InputStream = content,
            AutoCloseStream = false,
            IfNoneMatch = "*"
        };
        await RunAsync(async token => await client.PutObjectAsync(request, token), cancellationToken);
    }

    public async Task<Stream?> OpenReadAsync(Guid id, CancellationToken cancellationToken)
    {
        var key = Key(id);
        return await RunAsync<Stream?>(async token =>
        {
            try
            {
                using var response = await client.GetObjectAsync(bucket, key, token);
                if (response.ContentLength is <= 0 or > ProfilePictureService.MaxUploadBytes)
                {
                    throw new FileStorageException();
                }

                // Read before returning so a failed transfer still uses the API's storage error response.
                var bytes = new byte[(int)response.ContentLength];
                await response.ResponseStream.ReadExactlyAsync(bytes, token);
                return new MemoryStream(bytes, writable: false);
            }
            catch (AmazonS3Exception exception) when (IsMissingObject(exception))
            {
                return null;
            }
        }, cancellationToken);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var key = Key(id);
        await RunAsync(async token =>
        {
            try
            {
                return await client.DeleteObjectAsync(bucket, key, token);
            }
            catch (AmazonS3Exception exception) when (IsMissingObject(exception))
            {
                return null;
            }
        }, cancellationToken);
    }

    private static async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(OperationTimeout);
        try
        {
            return await operation(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new FileStorageException();
        }
        catch (Exception exception) when (exception is AmazonClientException or AmazonServiceException or
            HttpRequestException or IOException && exception is not FileStorageException)
        {
            throw new FileStorageException();
        }
    }

    private static bool IsMissingObject(AmazonS3Exception exception) =>
        exception.StatusCode == HttpStatusCode.NotFound && exception.ErrorCode is "NoSuchKey" or "NotFound" or "" or null;

    private static string Key(Guid id) => id == Guid.Empty
        ? throw new FileStorageException()
        : $"profile-pictures/{id:N}";
}

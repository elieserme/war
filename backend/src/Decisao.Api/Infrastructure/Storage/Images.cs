using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Settings;

namespace Decisao.Api.Infrastructure.Storage;

/// <summary>
/// The images of the API: each upload is processed (at most IMAGE_MAX_CONCURRENT at once)
/// and kept with its thumbnail under a key of its owner ({companyId}/products/{id}/…)
/// </summary>
public sealed class Images(IObjectStorage storage, AppSettings settings, ILogger<Images> log)
{
    private const string CacheControl = "public, max-age=31536000, immutable";

    private readonly SemaphoreSlim permits = new(Math.Max(settings.ImageMaxConcurrent, 1));

    /// <summary>413 above MAX_UPLOAD_BYTES, naming the limit</summary>
    public void CheckSize(long size)
    {
        if (size > settings.MaxUploadBytes)
        {
            throw new Problem(413, "payload_too_large", "Arquivo muito grande",
                $"O arquivo pode ter no máximo {settings.MaxUploadBytes / (1024 * 1024)} MB.").ToException();
        }
    }

    private async Task<string> Upload(string prefix, byte[] data, CancellationToken ct)
    {
        CheckSize(data.Length);
        ProcessedImage processed;
        await permits.WaitAsync(ct);
        try
        {
            processed = ImageProcessor.Process(data);
        }
        finally
        {
            permits.Release();
        }
        var key = $"{prefix}/{Ids.New()}.{processed.Extension}";
        await storage.Put(key, processed.Image, processed.ContentType, CacheControl, ct);
        try
        {
            await storage.Put(ImageUrls.ThumbnailKey(key), processed.Thumbnail, processed.ContentType, CacheControl, ct);
        }
        catch
        {
            await Delete(key);
            throw;
        }
        return key;
    }

    /// <summary>Removes an image and its thumbnail; a failure leaves an orphan, never a failed request</summary>
    public async Task Delete(string key)
    {
        foreach (var each in new[] { key, ImageUrls.ThumbnailKey(key) })
        {
            try
            {
                await storage.Delete(each);
            }
            catch (Exception e)
            {
                log.LogWarning(e, "Could not delete {Key} from the storage", each);
            }
        }
    }

    /// <summary>
    /// Uploads the bytes (null removes the image), then runs swap with the new key, which
    /// stores it (in its transaction) and answers the key it replaces. The old files are
    /// deleted only after that; if swap fails, the new ones are.
    /// </summary>
    public async Task Replace(string prefix, byte[]? data, Func<string?, Task<string?>> swap, CancellationToken ct = default)
    {
        var key = data is null ? null : await Upload(prefix, data, ct);
        string? previous;
        try
        {
            previous = await swap(key);
        }
        catch
        {
            if (key is not null)
            {
                await Delete(key);
            }
            throw;
        }
        if (previous is not null && previous != key)
        {
            await Delete(previous);
        }
    }
}

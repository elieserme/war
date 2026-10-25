using System.Collections.Concurrent;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using SkiaSharp;

namespace Decisao.Api.Core;

/// <summary>
/// Object storage (02 §9.1). The database keeps only the key, never a URL: URLs are made
/// per response, public when S3_PUBLIC_BASE_URL is set, presigned otherwise.
/// </summary>
public interface IStorage
{
    Task Put(string key, byte[] bytes, string contentType, string cacheControl);

    Task Delete(string key);

    string PresignedGet(string key, TimeSpan ttl, string? downloadName = null);

    // Present when S3_PUBLIC_BASE_URL is set
    string? PublicUrl(string key);

    // The object's bytes, null when it does not exist
    Task<byte[]?> Read(string key);
}

// Storage in memory, for tests (STORAGE_BACKEND=memory); URLs point nowhere
public sealed class MemoryStorage : IStorage
{
    public sealed record StoredObject(byte[] Bytes, string ContentType, string CacheControl);

    public ConcurrentDictionary<string, StoredObject> Objects { get; } = new();

    public Task Put(string key, byte[] bytes, string contentType, string cacheControl)
    {
        Objects[key] = new StoredObject((byte[])bytes.Clone(), contentType, cacheControl);
        return Task.CompletedTask;
    }

    public Task Delete(string key)
    {
        Objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public string PresignedGet(string key, TimeSpan ttl, string? downloadName = null) =>
        $"memory://{key}?ttl={(long)ttl.TotalSeconds}";

    public string? PublicUrl(string key) => null;

    public Task<byte[]?> Read(string key) => Task.FromResult(Objects.TryGetValue(key, out var found) ? found.Bytes : null);
}

/// <summary>Storage on any S3 compatible service (RustFS, MinIO, Cloudflare R2, AWS S3)</summary>
public sealed class S3Storage : IStorage
{
    private readonly AmazonS3Client s3;
    private readonly string bucket;
    private readonly string? publicBaseUrl;

    public S3Storage(Settings settings)
    {
        var config = new AmazonS3Config
        {
            ServiceURL = settings.S3Endpoint,
            ForcePathStyle = settings.S3ForcePathStyle,
            AuthenticationRegion = settings.S3Region,
            // The SDK 4 sends a CRC checksum as a trailer of a chunked body (STREAMING-...-PAYLOAD-TRAILER)
            // by default, which the S3 compatible services do not all take: only when the operation asks
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        s3 = settings.S3AccessKeyId is { } id
            ? new AmazonS3Client(new BasicAWSCredentials(id, settings.S3SecretAccessKey), config)
            : new AmazonS3Client(config);
        bucket = settings.S3Bucket;
        publicBaseUrl = settings.S3PublicBaseUrl?.TrimEnd('/');
    }

    public async Task Put(string key, byte[] bytes, string contentType, string cacheControl)
    {
        using var stream = new MemoryStream(bytes);
        // The bytes are in memory: one signed body, without the chunked encoding
        var request = new PutObjectRequest
        {
            BucketName = bucket,
            Key = key,
            InputStream = stream,
            ContentType = contentType,
            UseChunkEncoding = false,
        };
        request.Headers.CacheControl = cacheControl;
        await s3.PutObjectAsync(request);
    }

    public async Task Delete(string key) => await s3.DeleteObjectAsync(bucket, key);

    public string PresignedGet(string key, TimeSpan ttl, string? downloadName = null)
    {
        var request = new GetPreSignedUrlRequest { BucketName = bucket, Key = key, Expires = DateTime.UtcNow.Add(ttl) };
        if (downloadName is not null)
        {
            request.ResponseHeaderOverrides.ContentDisposition = $"attachment; filename=\"{downloadName}\"";
        }
        return s3.GetPreSignedURL(request);
    }

    public string? PublicUrl(string key) => publicBaseUrl is null ? null : publicBaseUrl + "/" + key;

    public async Task<byte[]?> Read(string key)
    {
        try
        {
            using var response = await s3.GetObjectAsync(bucket, key);
            using var bytes = new MemoryStream();
            await response.ResponseStream.CopyToAsync(bytes);
            return bytes.ToArray();
        }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}

/// <summary>
/// Normalizes uploaded images (02 §9.3): JPEG, PNG or WebP by content, at most 8000×8000,
/// turned by the EXIF orientation, without metadata, at most 1600 px on the longest side
/// plus a 320 px thumbnail. Written as JPEG (quality 82), or PNG when there is transparency.
/// Decoding takes a lot of memory, so at most IMAGE_MAX_CONCURRENT run at once.
/// </summary>
public sealed class ImageProcessor(Settings settings)
{
    private const int MaxInputSide = 8000;
    private const int MaxSide = 1600;
    private const int ThumbSide = 320;
    private const int JpegQuality = 82;

    public sealed record ProcessedImage(byte[] Image, byte[] Thumbnail, string ContentType, string Extension);

    private readonly SemaphoreSlim permits = new(settings.ImageMaxConcurrent);

    public async Task<ProcessedImage> Process(byte[] bytes)
    {
        if (!IsJpeg(bytes) && !IsPng(bytes) && !IsWebp(bytes))
        {
            throw new Problem(415, "unsupported_media_type", "Tipo de arquivo não suportado", "Envie uma imagem JPEG, PNG ou WebP.");
        }
        await permits.WaitAsync();
        try
        {
            using var codec = SKCodec.Create(new SKMemoryStream(bytes)) ?? throw Invalid();
            if (codec.Info.Width > MaxInputSide || codec.Info.Height > MaxInputSide)
            {
                throw Problem.Validation("file", "A imagem pode ter no máximo 8000×8000 pixels.");
            }
            var alpha = codec.Info.AlphaType != SKAlphaType.Opaque;
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888,
                alpha ? SKAlphaType.Premul : SKAlphaType.Opaque);
            using var decoded = new SKBitmap(info);
            var result = codec.GetPixels(info, decoded.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                throw Invalid();
            }
            using var source = Orient(decoded, codec.EncodedOrigin);
            using var image = Scale(source, MaxSide);
            using var thumbnail = Scale(image, ThumbSide);
            return alpha
                ? new ProcessedImage(Encode(image, SKEncodedImageFormat.Png), Encode(thumbnail, SKEncodedImageFormat.Png), "image/png", "png")
                : new ProcessedImage(Encode(image, SKEncodedImageFormat.Jpeg), Encode(thumbnail, SKEncodedImageFormat.Jpeg), "image/jpeg", "jpg");
        }
        finally
        {
            permits.Release();
        }
    }

    // EXIF orientations 2 to 8: mirrors and quarter turns that show the photo upright
    private static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default)
        {
            return source.Copy();
        }
        int w = source.Width, h = source.Height;
        var turned = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom
            or SKEncodedOrigin.LeftBottom;
        var target = new SKBitmap(new SKImageInfo(turned ? h : w, turned ? w : h, source.ColorType, source.AlphaType));
        using var canvas = new SKCanvas(target);
        var matrix = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        canvas.SetMatrix(matrix);
        using var image = SKImage.FromBitmap(source);
        canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
        return target;
    }

    // Fits the longest side in maxSide (never enlarging); halves first, to keep the detail
    private static SKBitmap Scale(SKBitmap source, int maxSide)
    {
        var longest = Math.Max(source.Width, source.Height);
        var ratio = Math.Min(1.0, (double)maxSide / longest);
        var targetWidth = Math.Max(1, (int)Math.Round(source.Width * ratio));
        var targetHeight = Math.Max(1, (int)Math.Round(source.Height * ratio));
        var current = source.Copy();
        int width = source.Width, height = source.Height;
        do
        {
            width = width / 2 >= targetWidth ? width / 2 : targetWidth;
            height = height / 2 >= targetHeight ? height / 2 : targetHeight;
            var next = current.Resize(new SKImageInfo(width, height, current.ColorType, current.AlphaType),
                new SKSamplingOptions(SKCubicResampler.Mitchell));
            current.Dispose();
            current = next;
        }
        while (width != targetWidth || height != targetHeight);
        return current;
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, JpegQuality);
        return data.ToArray();
    }

    private static bool IsJpeg(byte[] b) => b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;

    private static bool IsPng(byte[] b) => b.AsSpan().StartsWith(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 0x1A, 10 });

    private static bool IsWebp(byte[] b) => b.Length >= 12 && b.AsSpan(0, 4).SequenceEqual("RIFF"u8) && b.AsSpan(8, 4).SequenceEqual("WEBP"u8);

    private static Problem Invalid() => Problem.Validation("file", "Imagem inválida ou corrompida.");
}

/// <summary>
/// Images kept in Storage (02 §9.2, §9.3): {prefix}/{uuid v7}.{ext} and its
/// {uuid v7}_thumb.{ext}. Keys are never reused, so objects are cached forever.
/// </summary>
public sealed class Images(IStorage storage, ImageProcessor processor, Settings settings, ILogger<Images> log)
{
    private const string CacheControl = "public, max-age=31536000, immutable";

    // For records answered as JSON, which cannot take the service
    public static Images? Instance { get; set; }

    public static string? UrlOf(string? key) => key is null ? null : Instance?.Url(key);

    public static string? ThumbnailUrlOf(string? key) => key is null ? null : Instance?.ThumbnailUrl(key);

    public string? Url(string? key) => key is null ? null
        : storage.PublicUrl(key) ?? storage.PresignedGet(key, TimeSpan.FromSeconds(settings.S3PresignTtlSeconds));

    public string? ThumbnailUrl(string? key) => key is null ? null : Url(ThumbnailKey(key));

    public Task<byte[]?> Read(string? key) => key is null ? Task.FromResult<byte[]?>(null) : storage.Read(key);

    // a/b/0192f7cc.png -> a/b/0192f7cc_thumb.png
    public static string ThumbnailKey(string key)
    {
        var dot = key.LastIndexOf('.');
        return key[..dot] + "_thumb" + key[dot..];
    }

    public async Task<byte[]> ReadFile(IFormFile file)
    {
        TooLarge(file.Length);
        using var bytes = new MemoryStream();
        await file.CopyToAsync(bytes);
        return bytes.ToArray();
    }

    /// <summary>
    /// Uploads the bytes (null removes the image), then runs swap with the new key, which
    /// stores it (in its transaction) and returns the key it replaces. The old objects are
    /// deleted only after the commit; if swap fails, the new ones are deleted.
    /// </summary>
    public async Task Replace(string? prefix, byte[]? bytes, Func<string?, Task<string?>> swap)
    {
        var key = bytes is null ? null : await Upload(prefix!, bytes);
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

    // A failure leaves an orphan for the cleanup job (02 §9.5), never a failed request
    public async Task Delete(string key)
    {
        foreach (var each in new[] { key, ThumbnailKey(key) })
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

    private void TooLarge(long size)
    {
        if (size > settings.MaxUploadBytes)
        {
            throw new Problem(413, "payload_too_large", "Arquivo muito grande",
                $"O arquivo pode ter no máximo {settings.MaxUploadBytes / (1024 * 1024)} MB.");
        }
    }

    private async Task<string> Upload(string prefix, byte[] bytes)
    {
        TooLarge(bytes.Length);
        var image = await processor.Process(bytes);
        var key = $"{prefix}/{Ids.New()}.{image.Extension}";
        await storage.Put(key, image.Image, image.ContentType, CacheControl);
        try
        {
            await storage.Put(ThumbnailKey(key), image.Thumbnail, image.ContentType, CacheControl);
        }
        catch
        {
            await Delete(key);
            throw;
        }
        return key;
    }
}

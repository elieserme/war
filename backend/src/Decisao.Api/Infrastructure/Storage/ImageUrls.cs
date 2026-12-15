using Decisao.Api.Common.Settings;

namespace Decisao.Api.Infrastructure.Storage;

/// <summary>The URLs of the stored images: public with S3_PUBLIC_BASE_URL, presigned otherwise</summary>
public sealed class ImageUrls(IObjectStorage storage, AppSettings settings)
{
    /// <summary>The URLs of the running app, for the views made outside of a request scope (the CRUD resources)</summary>
    public static ImageUrls? Current { get; set; }

    private readonly TimeSpan ttl = TimeSpan.FromSeconds(settings.S3PresignTtlSeconds);

    /// <summary>A temporary link to a private file (a support attachment), never the public URL</summary>
    public string Presigned(string key) => storage.PresignedGet(key, ttl);

    public string? Url(string? key) => key is null ? null : storage.PublicUrl(key) ?? storage.PresignedGet(key, ttl);

    public string? ThumbnailUrl(string? key) => key is null ? null : Url(ThumbnailKey(key));

    public static string ThumbnailKey(string key)
    {
        var dot = key.LastIndexOf('.');
        return dot >= 0 ? key[..dot] + "_thumb" + key[dot..] : key + "_thumb";
    }
}

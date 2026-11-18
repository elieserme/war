namespace Decisao.Api.Infrastructure.Storage;

/// <summary>The files of the API (images, logos, avatars): S3 compatible, or in memory for tests (STORAGE_BACKEND)</summary>
public interface IObjectStorage
{
    Task Put(string key, byte[] data, string contentType, string cacheControl, CancellationToken ct = default);

    Task Delete(string key, CancellationToken ct = default);

    /// <summary>Removes every object under the prefix; answers how many</summary>
    Task<int> DeletePrefix(string prefix, CancellationToken ct = default);

    string PresignedGet(string key, TimeSpan ttl);

    /// <summary>The public URL of a key, when S3_PUBLIC_BASE_URL is set</summary>
    string? PublicUrl(string key);

    Task<byte[]?> Read(string key, CancellationToken ct = default);
}

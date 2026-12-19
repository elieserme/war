using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Infrastructure.Storage;

public interface IFileStorage
{
    Task PutAsync(string key, byte[] data, string contentType, string cacheControl, CancellationToken ct = default);
    Task DeleteAsync(string key, CancellationToken ct = default);
    Task<byte[]?> ReadAsync(string key, CancellationToken ct = default);
    Task<bool> PingAsync(CancellationToken ct = default);
    string GetUrl(string key, TimeSpan presignTtl);
}

public sealed class MemoryFileStorage : IFileStorage
{
    private readonly ConcurrentDictionary<string, (byte[] Data, string ContentType, DateTimeOffset Modified)> _objects = new(StringComparer.Ordinal);

    public Task PutAsync(string key, byte[] data, string contentType, string cacheControl, CancellationToken ct = default)
    {
        _objects[key] = (data, contentType, DateTimeOffset.UtcNow);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        _objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task<byte[]?> ReadAsync(string key, CancellationToken ct = default) =>
        Task.FromResult(_objects.TryGetValue(key, out var entry) ? entry.Data : null);

    public Task<bool> PingAsync(CancellationToken ct = default) => Task.FromResult(true);

    public string GetUrl(string key, TimeSpan presignTtl) =>
        $"memory://{key}?ttl={(long)presignTtl.TotalSeconds}";
}

/// <summary>
/// Zero-reflection Native AOT S3-compatible client using pure BCL AWS Signature Version 4
/// over HttpClient (supports RustFS, MinIO, Cloudflare R2, AWS S3 without AWSSDK reflection overhead).
/// </summary>
public sealed class S3SigV4FileStorage : IFileStorage
{
    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly string _bucket;
    private readonly string _region;
    private readonly string _accessKey;
    private readonly string _secretKey;
    private readonly string _publicBaseUrl;
    private readonly bool _forcePathStyle;

    public S3SigV4FileStorage(HttpClient http, AppSettings settings)
    {
        _http = http;
        _endpoint = new Uri(settings.S3Endpoint);
        _bucket = settings.S3Bucket;
        _region = settings.S3Region;
        _accessKey = settings.S3AccessKeyId;
        _secretKey = settings.S3SecretAccessKey;
        _publicBaseUrl = settings.S3PublicBaseUrl;
        _forcePathStyle = settings.S3ForcePathStyle;
    }

    public async Task PutAsync(string key, byte[] data, string contentType, string cacheControl, CancellationToken ct = default)
    {
        var (uri, canonicalUri, host) = BuildObjectUri(key);
        using var req = new HttpRequestMessage(HttpMethod.Put, uri)
        {
            Content = new ByteArrayContent(data)
        };
        req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        if (!string.IsNullOrEmpty(cacheControl))
            req.Headers.TryAddWithoutValidation("Cache-Control", cacheControl);
        if (cacheControl.StartsWith("private", StringComparison.OrdinalIgnoreCase))
            req.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment");

        SignRequest(req, "PUT", canonicalUri, host, data);
        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
    }

    public async Task DeleteAsync(string key, CancellationToken ct = default)
    {
        var (uri, canonicalUri, host) = BuildObjectUri(key);
        using var req = new HttpRequestMessage(HttpMethod.Delete, uri);
        SignRequest(req, "DELETE", canonicalUri, host, []);
        using var resp = await _http.SendAsync(req, ct);
        if (resp.StatusCode != HttpStatusCode.NotFound)
            resp.EnsureSuccessStatusCode();
    }

    public async Task<byte[]?> ReadAsync(string key, CancellationToken ct = default)
    {
        var (uri, canonicalUri, host) = BuildObjectUri(key);
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        SignRequest(req, "GET", canonicalUri, host, []);
        using var resp = await _http.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        try
        {
            var (uri, canonicalUri, host) = BuildBucketUri();
            using var req = new HttpRequestMessage(HttpMethod.Head, uri);
            SignRequest(req, "HEAD", canonicalUri, host, []);
            using var resp = await _http.SendAsync(req, ct);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public string GetUrl(string key, TimeSpan presignTtl)
    {
        if (!string.IsNullOrEmpty(_publicBaseUrl))
            return $"{_publicBaseUrl}/{EncodeKeyPath(key)}";

        return BuildPresignedGetUrl(key, presignTtl, DateTimeOffset.UtcNow);
    }

    public string BuildPresignedGetUrl(string key, TimeSpan ttl, DateTimeOffset now)
    {
        var (uri, canonicalUri, host) = BuildObjectUri(key);
        if (string.IsNullOrEmpty(_accessKey) || string.IsNullOrEmpty(_secretKey))
            return uri.ToString();

        var amzDate = now.UtcDateTime.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
        var dateStamp = now.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var credentialScope = $"{dateStamp}/{_region}/s3/aws4_request";
        var expires = Math.Clamp((long)ttl.TotalSeconds, 1, 604800).ToString(CultureInfo.InvariantCulture);

        var query = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["X-Amz-Algorithm"] = "AWS4-HMAC-SHA256",
            ["X-Amz-Credential"] = $"{_accessKey}/{credentialScope}",
            ["X-Amz-Date"] = amzDate,
            ["X-Amz-Expires"] = expires,
            ["X-Amz-SignedHeaders"] = "host"
        };

        var canonicalQuery = string.Join('&', query.Select(kv => $"{AwsEscape(kv.Key)}={AwsEscape(kv.Value)}"));
        var canonicalHeaders = $"host:{host}\n";
        var canonicalRequest = $"GET\n{canonicalUri}\n{canonicalQuery}\n{canonicalHeaders}\nhost\nUNSIGNED-PAYLOAD";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{credentialScope}\n{Sha256Hex(Encoding.UTF8.GetBytes(canonicalRequest))}";
        var signingKey = DeriveSigningKey(_secretKey, dateStamp, _region, "s3");
        var signature = Convert.ToHexStringLower(HmacSha256(signingKey, stringToSign));

        return $"{uri}?{canonicalQuery}&X-Amz-Signature={signature}";
    }

    private void SignRequest(HttpRequestMessage req, string method, string canonicalUri, string host, byte[] payload)
    {
        if (string.IsNullOrEmpty(_accessKey) || string.IsNullOrEmpty(_secretKey))
            return;

        var now = DateTimeOffset.UtcNow;
        var amzDate = now.UtcDateTime.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
        var dateStamp = now.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var payloadHash = Sha256Hex(payload);
        var credentialScope = $"{dateStamp}/{_region}/s3/aws4_request";

        req.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        req.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);

        var canonicalHeaders = $"host:{host}\nx-amz-content-sha256:{payloadHash}\nx-amz-date:{amzDate}\n";
        const string signedHeaders = "host;x-amz-content-sha256;x-amz-date";
        var canonicalRequest = $"{method}\n{canonicalUri}\n\n{canonicalHeaders}\n{signedHeaders}\n{payloadHash}";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{credentialScope}\n{Sha256Hex(Encoding.UTF8.GetBytes(canonicalRequest))}";
        var signingKey = DeriveSigningKey(_secretKey, dateStamp, _region, "s3");
        var signature = Convert.ToHexStringLower(HmacSha256(signingKey, stringToSign));

        req.Headers.TryAddWithoutValidation("Authorization",
            $"AWS4-HMAC-SHA256 Credential={_accessKey}/{credentialScope}, SignedHeaders={signedHeaders}, Signature={signature}");
    }

    private (Uri Uri, string CanonicalUri, string Host) BuildObjectUri(string key)
    {
        var encodedKey = EncodeKeyPath(key);
        if (_forcePathStyle)
        {
            var host = _endpoint.IsDefaultPort ? _endpoint.Host : $"{_endpoint.Host}:{_endpoint.Port}";
            var canonical = $"/{AwsEscape(_bucket)}/{encodedKey}";
            return (new Uri($"{_endpoint.Scheme}://{host}{canonical}"), canonical, host);
        }
        else
        {
            var host = _endpoint.IsDefaultPort ? $"{_bucket}.{_endpoint.Host}" : $"{_bucket}.{_endpoint.Host}:{_endpoint.Port}";
            var canonical = $"/{encodedKey}";
            return (new Uri($"{_endpoint.Scheme}://{host}{canonical}"), canonical, host);
        }
    }

    private (Uri Uri, string CanonicalUri, string Host) BuildBucketUri()
    {
        if (_forcePathStyle)
        {
            var host = _endpoint.IsDefaultPort ? _endpoint.Host : $"{_endpoint.Host}:{_endpoint.Port}";
            var canonical = $"/{AwsEscape(_bucket)}";
            return (new Uri($"{_endpoint.Scheme}://{host}{canonical}"), canonical, host);
        }
        else
        {
            var host = _endpoint.IsDefaultPort ? $"{_bucket}.{_endpoint.Host}" : $"{_bucket}.{_endpoint.Host}:{_endpoint.Port}";
            return (new Uri($"{_endpoint.Scheme}://{host}/"), "/", host);
        }
    }

    private static string EncodeKeyPath(string key) =>
        string.Join('/', key.TrimStart('/').Split('/').Select(AwsEscape));

    private static string AwsEscape(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            if ((b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9') || b is (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~')
                sb.Append((char)b);
            else
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    private static string Sha256Hex(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static byte[] DeriveSigningKey(string secretKey, string dateStamp, string region, string service)
    {
        var kDate = HmacSha256(Encoding.UTF8.GetBytes("AWS4" + secretKey), dateStamp);
        var kRegion = HmacSha256(kDate, region);
        var kService = HmacSha256(kRegion, service);
        return HmacSha256(kService, "aws4_request");
    }

    private static byte[] HmacSha256(byte[] key, string data)
    {
        using var hmac = new HMACSHA256(key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
    }
}

/// <summary>
/// Validates image uploads (PNG/JPEG/WebP magic bytes + max size) and builds storage URLs without GDI+/SkiaSharp.
/// </summary>
public sealed class ImageService
{
    public IFileStorage Storage { get; }
    private readonly long _maxUploadBytes;
    private readonly TimeSpan _presignTtl;

    public ImageService(IFileStorage storage, AppSettings settings)
    {
        Storage = storage;
        _maxUploadBytes = settings.MaxUploadBytes;
        _presignTtl = TimeSpan.FromSeconds(Math.Max(settings.S3PresignTtlSeconds, 60));
    }

    public string? UrlOf(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : Storage.GetUrl(path, _presignTtl);

    public string? ThumbUrlOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return Storage.GetUrl(ThumbKeyOf(path), _presignTtl);
    }

    public static string ThumbKeyOf(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot > 0 ? $"{path[..dot]}_thumb{path[dot..]}" : $"{path}_thumb";
    }

    public async Task<string> UploadAsync(HttpRequest request, string tenantId, string folder, Guid entityId, CancellationToken ct)
    {
        var (key, _) = await UploadWithFormAsync(request, tenantId, folder, entityId, ct);
        return key;
    }

    public async Task<(string Key, IFormCollection Form)> UploadWithFormAsync(HttpRequest request, string tenantId, string folder, Guid entityId, CancellationToken ct)
    {
        if (!request.HasFormContentType)
            throw ProblemException.UnsupportedMediaType();

        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file")
            ?? throw ProblemException.Invalid("file", "Envie uma imagem no campo 'file'.");
        if (file.Length <= 0)
            throw ProblemException.Invalid("file", "Arquivo vazio.");
        if (file.Length > _maxUploadBytes)
            throw new ProblemException(StatusCodes.Status413PayloadTooLarge, "payload_too_large", "Arquivo muito grande", "A imagem passa do limite de 10 MB.");

        byte[] bytes;
        await using (var ms = new MemoryStream((int)file.Length))
        {
            await file.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }

        var processed = ImageProcessor.Process(bytes);
        var key = $"{tenantId}/{folder}/{entityId}/{Guid.CreateVersion7()}.{processed.Extension}";
        const string cacheControl = "public, max-age=31536000, immutable";
        await Storage.PutAsync(key, processed.Image, processed.ContentType, cacheControl, ct);
        await Storage.PutAsync(ThumbKeyOf(key), processed.Thumbnail, processed.ContentType, cacheControl, ct);
        return (key, form);
    }

    public static (string Ext, string ContentType) DetectImageFormat(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            return (".png", "image/png");
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return (".jpg", "image/jpeg");
        if (data.Length >= 12 && data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F' &&
            data[8] == (byte)'W' && data[9] == (byte)'E' && data[10] == (byte)'B' && data[11] == (byte)'P')
            return (".webp", "image/webp");

        throw ProblemException.Invalid("file", "Formato de imagem inválido (use PNG, JPEG ou WebP).");
    }
}

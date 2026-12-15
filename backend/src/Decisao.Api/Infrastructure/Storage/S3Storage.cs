using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Decisao.Api.Common.Settings;

namespace Decisao.Api.Infrastructure.Storage;

/// <summary>STORAGE_BACKEND=s3: a bucket of S3, MinIO or R2 (S3_* variables)</summary>
public sealed class S3Storage : IObjectStorage
{
    private readonly AmazonS3Client client;
    private readonly string bucket;
    private readonly string publicBase;

    public S3Storage(AppSettings settings)
    {
        if (!Uri.TryCreate(settings.S3Endpoint, UriKind.Absolute, out var endpoint))
        {
            throw new InvalidOperationException($"S3_ENDPOINT: \"{settings.S3Endpoint}\" is not a URL");
        }
        var config = new AmazonS3Config
        {
            ServiceURL = endpoint.ToString(),
            ForcePathStyle = settings.S3ForcePathStyle,
            AuthenticationRegion = settings.S3Region,
            UseHttp = endpoint.Scheme == "http",
        };
        AWSCredentials credentials = settings.S3AccessKeyId.Length > 0 && settings.S3SecretAccessKey.Length > 0
            ? new BasicAWSCredentials(settings.S3AccessKeyId, settings.S3SecretAccessKey)
            : new AnonymousAWSCredentials();
        client = new AmazonS3Client(credentials, config);
        bucket = settings.S3Bucket;
        publicBase = settings.S3PublicBaseUrl;
    }

    /// <summary>
    /// Writes the object. A private one (cache control "private…": the PDFs, XMLs and the files
    /// of the support) is sent as a download, never shown by the browser in the API's or the
    /// bucket's origin (API-18)
    /// </summary>
    public Task Put(string key, byte[] data, string contentType, string cacheControl, CancellationToken ct = default)
    {
        var request = new PutObjectRequest
        {
            BucketName = bucket,
            Key = key,
            InputStream = new MemoryStream(data),
            ContentType = contentType,
        };
        request.Headers.CacheControl = cacheControl;
        if (cacheControl.StartsWith("private", StringComparison.Ordinal))
        {
            request.Headers.ContentDisposition = "attachment";
        }
        return client.PutObjectAsync(request, ct);
    }

    public Task Delete(string key, CancellationToken ct = default) =>
        client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = key }, ct);

    public async Task<int> DeletePrefix(string prefix, CancellationToken ct = default)
    {
        var n = 0;
        var request = new ListObjectsV2Request { BucketName = bucket, Prefix = prefix };
        ListObjectsV2Response page;
        do
        {
            page = await client.ListObjectsV2Async(request, ct);
            foreach (var o in page.S3Objects ?? [])
            {
                await Delete(o.Key, ct);
                n++;
            }
            request.ContinuationToken = page.NextContinuationToken;
        }
        while (page.IsTruncated == true);
        return n;
    }

    public async IAsyncEnumerable<(string Key, DateTime Modified)> List(string prefix,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var request = new ListObjectsV2Request { BucketName = bucket, Prefix = prefix };
        ListObjectsV2Response page;
        do
        {
            page = await client.ListObjectsV2Async(request, ct);
            foreach (var o in page.S3Objects ?? [])
            {
                // An object without a date counts as written now: never old enough to delete
                yield return (o.Key, (o.LastModified ?? DateTime.UtcNow).ToUniversalTime());
            }
            request.ContinuationToken = page.NextContinuationToken;
        }
        while (page.IsTruncated == true);
    }

    public async Task Ping(CancellationToken ct = default)
    {
        // A page of one key: answers for a bucket that exists and the credentials can read
        await client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, MaxKeys = 1 }, ct);
    }

    /// <summary>
    /// Links a private file as a download (response-content-disposition): an &lt;img&gt; still
    /// shows it, but opening the link never renders an uploaded PDF or HTML in the browser (API-18)
    /// </summary>
    public string PresignedGet(string key, TimeSpan ttl)
    {
        try
        {
            return client.GetPreSignedURL(new GetPreSignedUrlRequest
            {
                BucketName = bucket,
                Key = key,
                Expires = DateTime.UtcNow + ttl,
                Verb = HttpVerb.GET,
                ResponseHeaderOverrides = new ResponseHeaderOverrides { ContentDisposition = "attachment" },
            });
        }
        catch (AmazonClientException)
        {
            return "";
        }
    }

    public string? PublicUrl(string key) => publicBase.Length > 0 ? publicBase + "/" + key : null;

    public async Task<byte[]?> Read(string key, CancellationToken ct = default)
    {
        try
        {
            using var response = await client.GetObjectAsync(bucket, key, ct);
            using var buffer = new MemoryStream();
            await response.ResponseStream.CopyToAsync(buffer, ct);
            return buffer.ToArray();
        }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }
}

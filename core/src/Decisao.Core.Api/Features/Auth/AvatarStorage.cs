using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Auth;

internal static partial class AuthParitySupport
{
    public static async Task<byte[]> ReadUploadBytesAsync(HttpRequest request, long maxUploadBytes, CancellationToken ct)
    {
        if (!request.HasFormContentType)
            throw ProblemException.UnsupportedMediaType();

        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file")
            ?? throw ProblemException.Invalid("file", "Envie uma imagem.");
        if (file.Length <= 0)
            throw ProblemException.Invalid("file", "Arquivo vazio.");
        if (file.Length > maxUploadBytes)
            throw new ProblemException(StatusCodes.Status413PayloadTooLarge, "payload_too_large", "Arquivo muito grande", "A imagem passa do limite de 10 MB.");
        await using var ms = new MemoryStream((int)file.Length);
        await file.CopyToAsync(ms, ct);
        return ms.ToArray();
    }

    public static string ThumbKeyOf(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot > 0 ? $"{path[..dot]}_thumb{path[dot..]}" : $"{path}_thumb";
    }

    public static async Task UploadWithThumbAsync(
        ImageService images, string key, byte[] bytes, string contentType, CancellationToken ct)
    {
        const string cacheControl = "public, max-age=31536000, immutable";
        await images.Storage.PutAsync(key, bytes, contentType, cacheControl, ct);
        await images.Storage.PutAsync(ThumbKeyOf(key), bytes, contentType, cacheControl, ct);
    }

    public static async Task UploadProcessedAsync(
        ImageService images, string key, ProcessedImage processed, CancellationToken ct)
    {
        const string cacheControl = "public, max-age=31536000, immutable";
        await images.Storage.PutAsync(key, processed.Image, processed.ContentType, cacheControl, ct);
        await images.Storage.PutAsync(ThumbKeyOf(key), processed.Thumbnail, processed.ContentType, cacheControl, ct);
    }

    public static async Task DeleteWithThumbSafeAsync(ImageService images, string key, CancellationToken ct)
    {
        try { await images.Storage.DeleteAsync(key, ct); } catch { /* best-effort cleanup */ }
        try { await images.Storage.DeleteAsync(ThumbKeyOf(key), ct); } catch { /* best-effort cleanup */ }
    }
}

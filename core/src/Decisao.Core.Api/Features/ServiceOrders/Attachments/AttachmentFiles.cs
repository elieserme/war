using System.Text;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static bool IsPdf(ReadOnlySpan<byte> data) => data.StartsWith("%PDF-"u8);

    private static bool TryDetectImage(ReadOnlySpan<byte> data, out string ext, out string mime)
    {
        try
        {
            (ext, mime) = ImageService.DetectImageFormat(data);
            return true;
        }
        catch (ProblemException)
        {
            ext = string.Empty;
            mime = string.Empty;
            return false;
        }
    }

    private static string SanitizeFileName(string? sent, bool isPdf)
    {
        var name = (sent ?? string.Empty).Trim();
        var slash = name.LastIndexOfAny(['/', '\\']);
        if (slash >= 0) name = name[(slash + 1)..];
        if (name.Length == 0) return isPdf ? "documento.pdf" : "foto.jpg";
        if (name.Length <= 255) return name;

        var sb = new StringBuilder(255);
        var count = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            if (count++ >= 255) break;
            sb.Append(rune);
        }
        return sb.ToString();
    }

    private static async Task SafeDeleteStorageAsync(IFileStorage storage, string key)
    {
        try
        {
            await storage.DeleteAsync(key, CancellationToken.None);
        }
        catch
        {
            // best-effort cleanup
        }
    }
}

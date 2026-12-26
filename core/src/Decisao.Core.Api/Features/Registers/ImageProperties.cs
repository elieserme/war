using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Registers;

// Tree responses build JSON nodes. Lists and details stream the same two fields directly.
internal static class ImageProperties
{
    private static (string? Url, string? Thumbnail) Resolve(CrudRecord record, IServiceProvider? services)
    {
        var images = services?.GetService<ImageService>();
        var path = record.GetString("imagePath");
        return (images?.UrlOf(path), images?.ThumbUrlOf(path));
    }

    internal static void Present(CrudRecord record, JsonObject view, IServiceProvider services)
    {
        var (url, thumbnail) = Resolve(record, services);
        view["imageUrl"] = url;
        view["imageThumbUrl"] = thumbnail;
    }

    internal static void Write(CrudRecord record, Utf8JsonWriter writer, IServiceProvider? services)
    {
        var (url, thumbnail) = Resolve(record, services);
        writer.WriteString("imageUrl", url);
        writer.WriteString("imageThumbUrl", thumbnail);
    }
}

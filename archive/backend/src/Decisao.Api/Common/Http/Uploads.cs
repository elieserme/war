using Decisao.Api.Common.Problems;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Decisao.Api.Common.Http;

/// <summary>The file of a multipart upload (field "file") and the other fields of the form (an altText, a kind)</summary>
public sealed record Upload(byte[] File, IReadOnlyDictionary<string, string> Fields)
{
    public string? Field(string name) => Fields.GetValueOrDefault(name);

    /// <summary>415 for another content type, 422 without the file</summary>
    public static async Task<Upload> Read(HttpRequest request, CancellationToken ct)
    {
        if (!(request.ContentType ?? "").StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || !MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || HeaderUtilities.RemoveQuotes(type.Boundary).Value is not { Length: > 0 } boundary)
        {
            throw Problem.UnsupportedMediaType().ToException();
        }
        var reader = new MultipartReader(boundary, request.Body);
        byte[]? file = null;
        var fields = new Dictionary<string, string>();
        try
        {
            while (await reader.ReadNextSectionAsync(ct) is { } section)
            {
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition))
                {
                    continue;
                }
                var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value ?? "";
                using var buffer = new MemoryStream();
                await section.Body.CopyToAsync(buffer, ct);
                if (name == "file" && file is null)
                {
                    file = buffer.ToArray();
                }
                else if (!fields.ContainsKey(name))
                {
                    fields[name] = System.Text.Encoding.UTF8.GetString(buffer.ToArray());
                }
            }
        }
        catch (InvalidDataException e)
        {
            throw Problem.BadRequest(e.Message).ToException();
        }
        return new Upload(file ?? throw Problem.Invalid("file", "Envie a imagem no campo file.").ToException(), fields);
    }
}

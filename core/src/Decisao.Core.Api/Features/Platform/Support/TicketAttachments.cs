using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Storage;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private const int MaxSubjectLen = 200;
    private const int MaxFiles = 5;
    private const int MaxFilesBytes = 10 << 20;

    private static readonly Dictionary<string, string> TicketCategories = new(StringComparer.Ordinal)
    {
        ["question"] = "Dúvida",
        ["problem"] = "Problema",
        ["billing"] = "Cobrança",
        ["suggestion"] = "Sugestão"
    };

    [GeneratedRegex("[^A-Za-z0-9._-]+")]
    private static partial Regex UnsafeFileNameRegex();

    private sealed record SentTicketFile(string Name, byte[] Data);
    private sealed record StoredTicketFile(Guid Id, string Name, string ContentType, string Key, int Size);
    private sealed record TicketInput(string CompanyId, Guid? UserId, string Subject, string Category, string Body, List<SentTicketFile> Files);

    private static async Task<TicketInput> ReadTicketInputAsync(HttpContext ctx, bool opening, CancellationToken ct)
    {
        var companyId = string.Empty;
        Guid? userId = null;
        var subject = string.Empty;
        var category = string.Empty;
        var body = string.Empty;
        var files = new List<SentTicketFile>();

        var contentType = ctx.Request.ContentType ?? string.Empty;
        if (!contentType.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            var json = await PlatformShared.ReadJsonObjectAsync(ctx, ct, allowEmpty: true);
            if (json.Count == 0) throw ProblemException.Invalid("request", "Informe o chamado.");
            foreach (var field in new[] { "subject", "category", "body", "message" })
                if (json[field] is { } value && value.GetValueKind() != JsonValueKind.String)
                    throw ProblemException.BadRequest("Campo de texto inválido.");
            companyId = (PlatformShared.GetString(json, "companyId") ?? string.Empty).Trim().ToUpperInvariant();
            if (!PlatformShared.TryGetGuid(json, "userId", out userId))
                throw ProblemException.Invalid("userId", "deve ser um UUID");
            subject = PlatformShared.GetString(json, "subject") ?? string.Empty;
            category = (PlatformShared.GetString(json, "category") ?? string.Empty).Trim().ToLowerInvariant();
            body = PlatformShared.GetString(json, "body") ?? PlatformShared.GetString(json, "message") ?? string.Empty;
        }
        else
        {
            if (!MediaTypeHeaderValue.TryParse(contentType, out var media) ||
                HeaderUtilities.RemoveQuotes(media.Boundary).Value is not { Length: > 0 } boundary)
            {
                throw ProblemException.UnsupportedMediaType();
            }

            var reader = new MultipartReader(boundary, ctx.Request.Body);
            try
            {
                while (await reader.ReadNextSectionAsync(ct) is { } section)
                {
                    if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disp))
                        continue;

                    using var ms = new MemoryStream();
                    await section.Body.CopyToAsync(ms, ct);
                    var data = ms.ToArray();
                    var fieldName = HeaderUtilities.RemoveQuotes(disp.Name).Value ?? string.Empty;
                    switch (fieldName)
                    {
                        case "files" or "file":
                            var fileName = HeaderUtilities.RemoveQuotes(disp.FileNameStar).Value
                                ?? HeaderUtilities.RemoveQuotes(disp.FileName).Value
                                ?? "file";
                            files.Add(new SentTicketFile(fileName, data));
                            break;
                        case "companyId":
                            companyId = Encoding.UTF8.GetString(data).Trim().ToUpperInvariant();
                            break;
                        case "userId":
                            var rawUid = Encoding.UTF8.GetString(data).Trim();
                            if (rawUid.Length > 0)
                            {
                                if (Guid.TryParse(rawUid, out var parsed))
                                    userId = parsed;
                                else
                                    throw ProblemException.Invalid("userId", "deve ser um UUID");
                            }
                            break;
                        case "subject":
                            subject = Encoding.UTF8.GetString(data);
                            break;
                        case "category":
                            category = Encoding.UTF8.GetString(data).Trim().ToLowerInvariant();
                            break;
                        case "body" or "message":
                            body = Encoding.UTF8.GetString(data);
                            break;
                    }
                }
            }
            catch (InvalidDataException ex)
            {
                throw ProblemException.BadRequest(ex.Message);
            }
        }

        var errors = new ValidationErrors();
        if (opening)
        {
            PlatformShared.CheckText(errors, "subject", subject, MaxSubjectLen);
            if (!TicketCategories.ContainsKey(category))
                errors.Add("category", "deve ser question, problem, billing ou suggestion");
        }
        PlatformShared.CheckText(errors, "body", body, MaxBodyLen);
        if (files.Count > MaxFiles)
            errors.Add("files", $"envie no máximo {MaxFiles} arquivos");
        errors.ThrowIfAny();

        return new TicketInput(companyId, userId, subject, category, body, files);
    }

    // Object storage cannot roll back with PostgreSQL. Keep keys for cleanup if a later upload or the ticket write fails.
    private static async Task<List<StoredTicketFile>> StoreTicketFilesAsync(
        IFileStorage storage,
        string companyId,
        Guid ticketId,
        List<SentTicketFile> files,
        CancellationToken ct)
    {
        var stored = new List<StoredTicketFile>();
        if (files.Count == 0)
            return stored;

        var totalBytes = 0;
        foreach (var f in files)
        {
            if (f.Data.Length == 0)
                throw ProblemException.Invalid($"files[{files.IndexOf(f)}]", "Arquivo vazio.");
            totalBytes += f.Data.Length;
            if (totalBytes > MaxFilesBytes)
                throw ProblemException.Invalid("files", "Os arquivos passam do limite de 10 MB.");
            if (DetectAttachmentMime(f.Data) is null)
                throw ProblemException.UnsupportedMediaType();
        }

        try
        {
            foreach (var f in files)
            {
                var fileId = Guid.CreateVersion7();
                var mime = DetectAttachmentMime(f.Data)!;
                var safeName = Path.GetFileName(f.Name.Replace('\\', '/')).Trim();
                if (string.IsNullOrWhiteSpace(safeName)) safeName = "anexo";
                if (safeName.Length > 200) safeName = safeName[^200..];
                var key = $"{companyId}/support/{ticketId}/{fileId}_{UnsafeFileNameRegex().Replace(safeName, "_")}";
                await storage.PutAsync(key, f.Data, mime, "private, max-age=86400", ct);
                stored.Add(new StoredTicketFile(fileId, safeName, mime, key, f.Data.Length));
            }
            return stored;
        }
        catch
        {
            await RemoveStoredFilesAsync(storage, stored);
            throw;
        }
    }

    private static async Task RemoveStoredFilesAsync(IFileStorage storage, List<StoredTicketFile> files)
    {
        foreach (var f in files)
        {
            try { await storage.DeleteAsync(f.Key); } catch { /* ignore cleanup error */ }
        }
    }

    private static string? DetectAttachmentMime(byte[] d)
    {
        if (d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return "image/jpeg";
        if (d.Length >= 8 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47 && d[4] == 0x0D && d[5] == 0x0A && d[6] == 0x1A && d[7] == 0x0A) return "image/png";
        if (d.Length >= 6 && (d.AsSpan(0, 6).SequenceEqual("GIF87a"u8) || d.AsSpan(0, 6).SequenceEqual("GIF89a"u8))) return "image/gif";
        if (d.Length > 12 && d.AsSpan(0, 4).SequenceEqual("RIFF"u8) && d.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return "image/webp";
        if (d.Length >= 5 && d.AsSpan(0, 5).SequenceEqual("%PDF-"u8)) return "application/pdf";
        return null;
    }
}

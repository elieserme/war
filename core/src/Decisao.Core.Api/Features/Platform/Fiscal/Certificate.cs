using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private static async Task<IResult> GetFiscalSettingsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var view = await db.ReadGlobalAsync(PlatformFiscalLogic.LoadSettingsViewAsync, ct);
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> PutFiscalSettingsAsync(
        HttpContext ctx,
        DbSession db,
        LocalNfseService nfse,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var view = await PlatformFiscalLogic.UpdateSettingsAsync(db, nfse, caller, body, ct);
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> PutFiscalCertificateAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        byte[] pfxBytes;
        string? password;

        var contentType = ctx.Request.ContentType ?? string.Empty;
        if (contentType.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            if (!MediaTypeHeaderValue.TryParse(contentType, out var media) ||
                HeaderUtilities.RemoveQuotes(media.Boundary).Value is not { Length: > 0 } boundary)
            {
                throw ProblemException.UnsupportedMediaType();
            }

            byte[]? fileData = null;
            password = null;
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
                    var name = HeaderUtilities.RemoveQuotes(disp.Name).Value ?? string.Empty;
                    if (name == "file")
                        fileData = data;
                    else if (name == "password")
                        password = Encoding.UTF8.GetString(data);
                }
            }
            catch (InvalidDataException ex)
            {
                throw ProblemException.BadRequest(ex.Message);
            }

            if (fileData is null || fileData.Length == 0)
                throw ProblemException.Invalid("file", "Envie o certificado A1 (.pfx ou .p12) no campo file.");
            pfxBytes = fileData;
        }
        else
        {
            var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
            var b64 = PlatformShared.GetString(body, "pfxBase64");
            password = PlatformShared.GetString(body, "password");
            if (string.IsNullOrWhiteSpace(b64))
                throw ProblemException.Invalid("pfxBase64", "Certificado em base64 obrigatório.");
            try
            {
                pfxBytes = Convert.FromBase64String(b64.Trim());
            }
            catch
            {
                throw ProblemException.Invalid("pfxBase64", "Certificado em base64 inválido.");
            }
        }

        if (string.IsNullOrWhiteSpace(password))
            throw ProblemException.Invalid("password", "Informe a senha do certificado.");

        var summary = CompanyCertificateInspector.Inspect(pfxBytes, password);

        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var current = await PlatformFiscalLogic.LockSettingsAsync(conn, tx, tok);
            if (!string.IsNullOrEmpty(current.Cnpj) && !string.IsNullOrEmpty(summary.Cnpj) &&
                !string.Equals(current.Cnpj, summary.Cnpj, StringComparison.Ordinal))
            {
                throw ProblemException.Invalid("file", "O CNPJ do certificado não confere com o CNPJ configurado.");
            }

            var vaultJson = JsonSerializer.Serialize(
                new SealedCertificatePayload(Convert.ToBase64String(pfxBytes), password),
                AppJsonContext.Default.SealedCertificatePayload);
            await storage.PutAsync(
                PlatformFiscalLogic.CertificateStorageKey,
                Encoding.UTF8.GetBytes(sealer.SealString(vaultJson)),
                "application/octet-stream",
                "no-store",
                tok);

            var validFrom = DateTimeOffset.Parse(summary.ValidFrom!, CultureInfo.InvariantCulture);
            var validUntil = DateTimeOffset.Parse(summary.ValidUntil!, CultureInfo.InvariantCulture);

            var upd = conn.Sql("""
                update platform_fiscal_settings
                set certificate_subject = $1,
                    certificate_cnpj = $2,
                    certificate_issuer = $3,
                    certificate_serial = $4,
                    certificate_thumbprint = $5,
                    certificate_valid_from = $6,
                    certificate_valid_until = $7,
                    certificate_uploaded_at = $8,
                    certificate_uploaded_by = $9,
                    updated_at = $8,
                    updated_by = $9
                where id = 1
                """, tx);
            await upd.ExecuteAsync([
                summary.Subject,
                summary.Cnpj,
                summary.Issuer,
                summary.Serial,
                summary.Thumbprint,
                validFrom,
                validUntil,
                now,
                caller.AccountId
            ], tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "fiscal.certificate_uploaded", "platform_fiscal_settings", "1",
                new JsonObject
                {
                    ["validUntil"] = PlatformShared.FormatInstant(validUntil),
                    ["serialNumber"] = summary.Serial
                }, now, tok);
            return true;
        }, ct);

        var view = await db.ReadGlobalAsync(PlatformFiscalLogic.LoadSettingsViewAsync, ct);
        return PlatformShared.JsonOk(view);
    }

    private static async Task<IResult> DeleteFiscalCertificateAsync(
        HttpContext ctx,
        DbSession db,
        IFileStorage storage,
        CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            await PlatformFiscalLogic.LockSettingsAsync(conn, tx, tok);

            var upd = conn.Sql("""
                update platform_fiscal_settings
                set certificate_subject = null,
                    certificate_cnpj = null,
                    certificate_issuer = null,
                    certificate_serial = null,
                    certificate_thumbprint = null,
                    certificate_valid_from = null,
                    certificate_valid_until = null,
                    certificate_uploaded_at = null,
                    certificate_uploaded_by = null,
                    updated_at = $1,
                    updated_by = $2
                where id = 1
                """, tx);
            await upd.ExecuteAsync([now, caller.AccountId], tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "fiscal.certificate_removed", "platform_fiscal_settings", "1", null, now, tok);
            return true;
        }, ct);

        await storage.DeleteAsync(PlatformFiscalLogic.CertificateStorageKey, ct);
        return Results.NoContent();
    }
}

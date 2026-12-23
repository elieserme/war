using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Npgsql;

namespace Decisao.Core.Api.Features.Fiscal;

internal static class StoreCertificate
{
    private const int Limit = 1 << 20;

    internal static async Task<IResult> ImportAsync(Guid storeId, HttpContext ctx, DbSession db,
        AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        var request = ctx.Request;
        if (!request.IsHttps)
            throw ProblemException.Forbidden("https_required", "O envio de certificado exige HTTPS.");
        if (request.ContentLength is not (> 0 and <= Limit) ||
            request.ContentType?.Split(';')[0].Trim().Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase) != true)
            throw InvalidUpload();

        var issuer = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select i.cnpj, c.fingerprint
                from fiscal_issuer i
                join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
                left join store_certificate c on (c.tenant_id,c.company_uuid,c.id) = (i.tenant_id,i.company_uuid,i.id)
                    and c.deleted_at is null
                where i.tenant_id = $1 and i.company_uuid = $2 and i.id = $3
                    and s.deleted_at is null and i.deleted_at is null
                """, conn);
            Bind(cmd, caller, storeId);
            await using var reader = await cmd.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token)) throw ProblemException.NotFound();
            return (Cnpj: reader.GetString(0), Previous: reader.IsDBNull(1) ? null : reader.GetString(1));
        }, ct);

        var (view, body, expected) = await UploadAsync(request, issuer.Cnpj, storeId, caller, settings, ct);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var mutex = tx.CreateCommand("""
            select i.cnpj from fiscal_issuer i
            join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
            where i.tenant_id = $1 and i.company_uuid = $2 and i.id = $3
                and s.deleted_at is null and i.deleted_at is null for update of s, i
            """);
        Bind(mutex, caller, storeId);
        if (await mutex.ExecuteScalarAsync(ct) is not string cnpj || cnpj != issuer.Cnpj)
            throw ProblemException.NotFound();

        await using var check = tx.CreateCommand("""
            select fingerprint from store_certificate
            where tenant_id = $1 and company_uuid = $2 and id = $3 and deleted_at is null
            """);
        Bind(check, caller, storeId);
        var current = await check.ExecuteScalarAsync(ct) as string;
        if (current == view.Fingerprint) return TypedResults.Ok(view);
        if (current != issuer.Previous || expected != null && expected != (current ?? ""))
            throw ProblemException.Conflict("certificate_changed", "Recarregue o certificado antes de substituir.");

        await using var save = tx.CreateCommand("""
            insert into store_certificate (tenant_id, company_uuid, id, fingerprint, valid_from, valid_until, body)
            values ($1,$2,$3,$4,$5,$6,$7)
            on conflict (tenant_id, company_uuid, id) do update set
                fingerprint = excluded.fingerprint, valid_from = excluded.valid_from,
                valid_until = excluded.valid_until, body = excluded.body
            where store_certificate.tenant_id = $1 and store_certificate.company_uuid = $2
                and store_certificate.deleted_at is null
            """);
        Bind(save, caller, storeId);
        save.Parameters.AddWithValue(view.Fingerprint);
        save.Parameters.AddWithValue(view.ValidFrom);
        save.Parameters.AddWithValue(view.ValidUntil);
        save.Parameters.AddWithValue(body);
        if (await save.ExecuteNonQueryAsync(ct) != 1) throw ProblemException.NotFound();
        await tx.AuditAsync("StoreCertificate", storeId, current is null ? AuditRevType.Create : AuditRevType.Update,
            JsonSerializer.Serialize(view, AppJsonContext.Default.StoreCertificateView), ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(view);
    }

    private static async Task<(StoreCertificateView View, byte[] Body, string? Expected)> UploadAsync(
        HttpRequest request, string cnpj, Guid storeId, CallerContext caller, AppSettings settings, CancellationToken ct)
    {
        try
        {
            var form = await request.ReadFormAsync(new FormOptions
            {
                MemoryBufferThreshold = Limit, MultipartBodyLengthLimit = Limit, ValueCountLimit = 3,
                ValueLengthLimit = 1024
            }, ct);
            if (form.Files.Count != 1 || form.Files.GetFile("file") is not { Length: > 0 and < Limit } file ||
                !string.Equals(Path.GetExtension(file.FileName), ".pfx", StringComparison.OrdinalIgnoreCase) ||
                form["password"].Count != 1 || form["password"][0] is not { Length: > 0 and <= 1024 } password ||
                form.Keys.Any(k => k is not ("password" or "previousFingerprint")) ||
                form["previousFingerprint"].Count > 1)
                throw InvalidUpload();
            var bytes = new byte[file.Length];
            try
            {
                await using var stream = file.OpenReadStream();
                await stream.ReadExactlyAsync(bytes, ct);
                var (view, body) = A1Certificate.Protect(bytes, password, cnpj, storeId, caller, settings);
                return (view, body, form["previousFingerprint"].FirstOrDefault());
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            throw InvalidUpload();
        }
    }

    private static void Bind(NpgsqlCommand cmd, CallerContext caller, Guid storeId)
    {
        cmd.Parameters.AddWithValue(caller.TenantId);
        cmd.Parameters.AddWithValue(caller.CompanyUuid);
        cmd.Parameters.AddWithValue(storeId);
    }

    private static ProblemException InvalidUpload() =>
        new(422, "invalid_upload", "Envio inválido", "Envie um único arquivo A1 .pfx e a senha em até 1 MiB.");
}

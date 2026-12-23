using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;
using Decisao.Core.Signing;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record SimulationDocument(Guid Id, string Model, Guid SaleId, string Status, int Revision,
    string? Digest, string? Protocol, DateTimeOffset CreatedAt, bool Simulation, Guid SeriesId, int Series, int Number);

internal static class SimulationDocuments
{
    internal static async Task<IResult> ListAsync(Guid storeId, string? status, HttpContext ctx,
        DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        var documents = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            // Offline creation is the issue time, even if the terminal reconnects days later.
            await using var cmd = new NpgsqlCommand("""
                select n.id, n.sale_id, n.digest, n.issued_at, n.series_id, n.series, n.number, n.revision
                from fiscal_issuer i
                join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
                left join lateral (
                    select c.id, c.sale_id, coalesce(c.digest, a.digest) as digest, c.issued_at, c.series_id,
                           f.series, c.number, case when a.id is null then 1 else 2 end as revision
                    from nfce_contingency c
                    join fiscal_series f on (f.tenant_id,f.company_uuid,f.store_id,f.id) =
                        (c.tenant_id,c.company_uuid,c.store_id,c.series_id)
                    left join nfce_signature a on (a.tenant_id,a.company_uuid,a.store_id,a.document_id) =
                        (c.tenant_id,c.company_uuid,c.store_id,c.id) and a.deleted_at is null
                    where c.tenant_id = $1 and c.company_uuid = $2 and c.store_id = $3
                      and c.deleted_at is null and f.deleted_at is null
                      and f.model = 65 and f.environment = 'homologation'
                      and ($4 is null or $4 = case when coalesce(c.digest, a.digest) is null then 'requested' else 'validated' end)
                    order by c.issued_at desc, c.id desc limit 100
                ) n on true
                where i.tenant_id = $1 and i.company_uuid = $2 and i.id = $3
                  and i.deleted_at is null and s.deleted_at is null
                order by n.issued_at desc, n.id desc
                """, conn);
            EstablishmentProfile.BindStore(cmd, caller, storeId);
            cmd.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Text, (object?)status ?? DBNull.Value);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) throw ProblemException.NotFound();
            var items = new List<SimulationDocument>();
            // Acceptance is revision 1 of the document. Dispatch outcomes have a separate lifecycle.
            do
            {
                if (r.IsDBNull(0)) break;
                var digest = r.IsDBNull(2) ? null : r.GetString(2);
                items.Add(new(r.GetGuid(0), "65", r.GetGuid(1), digest is null ? "requested" : "validated", r.GetInt32(7), digest, null,
                    r.GetFieldValue<DateTimeOffset>(3), true, r.GetGuid(4), r.GetInt32(5), r.GetInt32(6)));
            } while (await r.ReadAsync(token));
            return items.ToArray();
        }, ct);
        return TypedResults.Ok(documents);
    }

    internal static async Task<IResult> XmlAsync(Guid storeId, Guid id, HttpContext ctx,
        DbSession db, AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        var archive = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select coalesce(a.body,c.body), coalesce(a.digest,c.digest), c.request_hash, c.sale_id, c.series_id, c.number,
                       a.id, a.fingerprint
                from nfce_contingency c
                join fiscal_series f on (f.tenant_id,f.company_uuid,f.store_id,f.id) =
                    (c.tenant_id,c.company_uuid,c.store_id,c.series_id)
                join fiscal_issuer i on (i.tenant_id,i.company_uuid,i.id) = (c.tenant_id,c.company_uuid,c.store_id)
                join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
                left join nfce_signature a on (a.tenant_id,a.company_uuid,a.store_id,a.document_id) =
                    (c.tenant_id,c.company_uuid,c.store_id,c.id) and a.deleted_at is null
                where c.tenant_id = $1 and c.company_uuid = $2 and c.store_id = $3 and c.id = $4
                  and coalesce(a.digest,c.digest) is not null
                  and f.model = 65 and f.environment = 'homologation' and f.deleted_at is null
                  and c.deleted_at is null and i.deleted_at is null and s.deleted_at is null
                """, conn);
            EstablishmentProfile.BindStore(cmd, caller, storeId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) throw ProblemException.NotFound();
            return ReadArchive(r);
        }, ct);
        return TypedResults.File(OpenArchive(archive, settings, caller, storeId, id), "application/xml", $"{id}.xml");
    }

    internal sealed record Archive(byte[] Body, string Digest, string Hash, Guid Sale, Guid Series, int Number,
        Guid? EventId, string Fingerprint);

    internal static Archive ReadArchive(NpgsqlDataReader r) =>
        new(r.GetFieldValue<byte[]>(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetGuid(4),
            r.GetInt32(5), r.IsDBNull(6) ? null : r.GetGuid(6), r.IsDBNull(7) ? "" : r.GetString(7));

    internal static byte[] OpenArchive(Archive archive, AppSettings settings, CallerContext caller, Guid storeId, Guid id)
    {
        var key = new byte[32];
        byte[] payload = [];
        try
        {
            if (!Convert.TryFromBase64String(settings.FiscalA1Key ?? "", key, out var size) || size != key.Length)
                throw new ProblemException(503, "fiscal_keyring_unavailable", "Chave indisponível", "Confira a chave fiscal.");
            if (archive.EventId is Guid eventId)
            {
                var aad = SigningJob.OutputContext(caller.TenantId, caller.CompanyUuid, storeId, id, eventId,
                    archive.Fingerprint, archive.Digest);
                var signed = new SecretSealer(key).UnsealBytes(archive.Body, aad);
                if (Convert.ToHexString(SHA256.HashData(signed)) != archive.Digest) throw Mismatch();
                return signed;
            }
            var context = NfceContingency.ArchiveContext(caller, storeId, id, archive.Digest);
            payload = new SecretSealer(key).UnsealBytes(archive.Body, context);
            if (Convert.ToHexString(SHA256.HashData(payload)) != archive.Hash) throw Mismatch();
            var note = JsonSerializer.Deserialize(payload, AppJsonContext.Default.ContingencyInput);
            if (note?.Id != id || note.SaleId != archive.Sale || note.SeriesId != archive.Series ||
                note.Number != archive.Number || note.Digest != archive.Digest || string.IsNullOrEmpty(note.SignedXml))
                throw Mismatch();
            var xml = Encoding.UTF8.GetBytes(note.SignedXml);
            if (Convert.ToHexString(SHA256.HashData(xml)) != archive.Digest) throw Mismatch();
            return xml;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            throw Mismatch();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(payload);
        }
    }

    internal static ProblemException Mismatch() =>
        ProblemException.Conflict("archive_mismatch", "Não foi possível confirmar a integridade do arquivo fiscal.");
}

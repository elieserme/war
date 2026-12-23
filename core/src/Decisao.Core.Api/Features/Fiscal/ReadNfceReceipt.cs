using System.Security.Cryptography;
using System.Text;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record NfceReceipt(Guid Id, Guid SaleId, string SignedXml, string Digest, string Protocol);

internal static class ReadNfceReceipt
{
    internal static async Task<IResult> ReadAsync(Guid storeId, Guid id, HttpContext ctx, DbSession db,
        AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";

        // Read authorization, cancellation and the exact signed artifact in one database snapshot.
        var receipt = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select coalesce(a.body,c.body), coalesce(a.digest,c.digest), c.request_hash, c.sale_id,
                       c.series_id, c.number, a.id, a.fingerprint, d.protocol, d.digest, d.access_key
                from nfce_dispatch d
                join nfce_contingency c on (c.tenant_id,c.company_uuid,c.store_id,c.id,c.sale_id) =
                    (d.tenant_id,d.company_uuid,d.store_id,d.document_id,d.sale_id)
                join sales_order o on (o.tenant_id,o.company_uuid,o.store_id,o.id) =
                    (d.tenant_id,d.company_uuid,d.store_id,d.sale_id)
                join fiscal_series f on (f.tenant_id,f.company_uuid,f.store_id,f.id) =
                    (c.tenant_id,c.company_uuid,c.store_id,c.series_id)
                join fiscal_issuer i on (i.tenant_id,i.company_uuid,i.id) = (d.tenant_id,d.company_uuid,d.store_id)
                join store s on (s.tenant_id,s.company_uuid,s.id) = (d.tenant_id,d.company_uuid,d.store_id)
                left join nfce_signature a on (a.tenant_id,a.company_uuid,a.store_id,a.document_id) =
                    (c.tenant_id,c.company_uuid,c.store_id,c.id) and a.deleted_at is null
                where d.tenant_id = $1 and d.company_uuid = $2 and d.store_id = $3 and d.document_id = $4
                  and d.status = 'authorized' and d.cancel_status is distinct from 'cancelled'
                  and f.model = 65 and f.environment = 'homologation'
                  and d.deleted_at is null and c.deleted_at is null and o.deleted_at is null
                  and f.deleted_at is null and i.deleted_at is null and s.deleted_at is null
                """, conn);
            EstablishmentProfile.BindStore(cmd, caller, storeId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) throw ProblemException.NotFound();
            if (r.IsDBNull(1) || r.IsDBNull(8) || r.IsDBNull(9)) throw SimulationDocuments.Mismatch();
            var archive = SimulationDocuments.ReadArchive(r);
            var protocol = r.GetString(8);
            if (protocol.Length is not (15 or 17) || !protocol.All(char.IsAsciiDigit) || archive.Digest != r.GetString(9))
                throw SimulationDocuments.Mismatch();

            var bytes = SimulationDocuments.OpenArchive(archive, settings, caller, storeId, id);
            try
            {
                var xml = Encoding.UTF8.GetString(bytes);
                if (!xml.Contains($"Id=\"NFe{r.GetString(10)}\"", StringComparison.Ordinal))
                    throw SimulationDocuments.Mismatch();
                return new NfceReceipt(id, archive.Sale, xml, archive.Digest, protocol);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }, ct);
        return TypedResults.Ok(receipt);
    }
}

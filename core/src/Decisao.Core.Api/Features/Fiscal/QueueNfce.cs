using System.Security.Cryptography;
using System.Text;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Fiscal;

internal static class QueueNfce
{
    internal static async Task<IResult> EnqueueAsync(Guid storeId, Guid id, HttpContext ctx, DbSession db,
        AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var (job, created) = await EnsureAsync(tx, caller, storeId, id, settings, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Json(job, AppJsonContext.Default.NfceDispatch, statusCode: created ? 202 : 200);
    }

    internal static async Task<(NfceDispatch Job, bool Created)> EnsureAsync(DbWriteTx tx, CallerContext caller,
        Guid storeId, Guid id, AppSettings settings, CancellationToken ct, bool newContingency = false)
    {
        // Serialize with signing and other queue requests. Read the job in a fresh statement after the lock.
        await using var source = tx.CreateCommand("""
            select c.sale_id, c.issued_at, c.number, c.terminal_id is not null, i.cnpj, f.series
            from nfce_contingency c
            join fiscal_series f on (f.tenant_id,f.company_uuid,f.store_id,f.id) =
                (c.tenant_id,c.company_uuid,c.store_id,c.series_id)
            join fiscal_issuer i on (i.tenant_id,i.company_uuid,i.id) = (c.tenant_id,c.company_uuid,c.store_id)
            join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
            where c.tenant_id = $1 and c.company_uuid = $2 and c.store_id = $3 and c.id = $4
              and f.model = 65 and f.environment = 'homologation' and i.state = 'SP'
              and c.deleted_at is null and f.deleted_at is null and i.deleted_at is null and s.deleted_at is null
            for update of c for share of i,s
            """);
        EstablishmentProfile.BindStore(source, caller, storeId);
        source.Parameters.AddWithValue(id);
        Guid sale;
        string prefix;
        await using (var r = await source.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
            sale = r.GetGuid(0);
            var local = r.GetFieldValue<DateTimeOffset>(1).ToOffset(TimeSpan.FromHours(-3));
            prefix = FormattableString.Invariant($"35{local:yyMM}{r.GetString(4)}65{r.GetInt32(5):000}{r.GetInt32(2):000000000}{(r.GetBoolean(3) ? 9 : 1)}");
        }

        var existing = await ReadNfceDispatch.FindAsync(tx.Connection, tx.Transaction, caller, storeId, id, ct);
        if (existing != null) return (existing, false);

        await using var archive = tx.CreateCommand("""
            select coalesce(a.body,c.body), coalesce(a.digest,c.digest), c.request_hash, c.sale_id,
                   c.series_id, c.number, a.id, a.fingerprint, o.status, a.sync_generation
            from nfce_contingency c
            join sales_order o on (o.tenant_id,o.company_uuid,o.store_id,o.id) =
                (c.tenant_id,c.company_uuid,c.store_id,c.sale_id)
            left join nfce_signature a on (a.tenant_id,a.company_uuid,a.store_id,a.document_id) =
                (c.tenant_id,c.company_uuid,c.store_id,c.id) and a.deleted_at is null
            where c.tenant_id = $1 and c.company_uuid = $2 and c.store_id = $3 and c.id = $4
              and c.deleted_at is null and o.deleted_at is null for share of o
            """);
        EstablishmentProfile.BindStore(archive, caller, storeId);
        archive.Parameters.AddWithValue(id);
        SimulationDocuments.Archive file;
        string? generation;
        await using (var r = await archive.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct) || r.GetString(8) != "completed")
                throw ProblemException.Conflict("source_changed", "Confira a venda concluída.");
            if (r.IsDBNull(1))
                throw ProblemException.Conflict("validated_nfe_required", "Assine a NFC-e antes de solicitar o envio.");
            file = SimulationDocuments.ReadArchive(r);
            // Only a contingency created in this transaction can inherit the current generation.
            // A restored signature may already have been submitted after the backup.
            generation = newContingency ? settings.SyncGeneration : r.IsDBNull(9) ? null : r.GetString(9);
        }
        var key = ReadKey(file, settings, caller, storeId, id, prefix);
        await using var insert = tx.CreateCommand("""
            with queued as (
                insert into nfce_dispatch
                    (tenant_id,company_uuid,store_id,document_id,sale_id,access_key,digest,status,
                     attempts,cancel_attempts,rechecked,next_attempt,sync_generation)
                values ($1,$2,$3,$4,$5,$6,$7,'pending',0,0,false,now(),$9)
                on conflict do nothing
                returning tenant_id,company_uuid,document_id,store_id,sale_id,status,next_attempt
            ), audited as (
                insert into audit_logs (tenant_id,company_uuid,user_id,entity_name,entity_id,action,new_values,created_at)
                select tenant_id,company_uuid,$8,'NfceDispatch',document_id::text,'create',to_jsonb(q),now()
                from queued q
                returning new_values
            )
            select q.next_attempt,a.new_values::text from queued q cross join audited a
            """);
        EstablishmentProfile.BindStore(insert, caller, storeId);
        insert.Parameters.AddWithValue(id);
        insert.Parameters.AddWithValue(sale);
        insert.Parameters.AddWithValue(key);
        insert.Parameters.AddWithValue(file.Digest);
        insert.Parameters.AddWithValue(caller.UserId);
        insert.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Text, (object?)generation ?? DBNull.Value);
        DateTimeOffset next;
        string snapshot;
        await using (var r = await insert.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw InvalidArchive();
            next = r.GetFieldValue<DateTimeOffset>(0);
            snapshot = r.GetString(1);
        }
        await tx.AuditAsync("NfceDispatch", id, AuditRevType.Create, snapshot, ct);
        return (new(id, key, "pending", 0, null, null, false, next), true);
    }

    private static string ReadKey(SimulationDocuments.Archive file, AppSettings settings, CallerContext caller,
        Guid storeId, Guid id, string prefix)
    {
        byte[] xml = [];
        try
        {
            xml = SimulationDocuments.OpenArchive(file, settings, caller, storeId, id);
            // Both validated profiles use this exact infNFe ID. Never take the key from the caller.
            var marker = "Id=\"NFe"u8;
            var start = xml.AsSpan().IndexOf(marker);
            if (start < 0 || xml.Length <= start + marker.Length + 44 || xml[start + marker.Length + 44] != '"')
                throw InvalidArchive();
            var key = Encoding.ASCII.GetString(xml, start + marker.Length, 44);
            if (!key.StartsWith(prefix, StringComparison.Ordinal) || !key.All(char.IsAsciiDigit) ||
                ContingencyXml.WithCheckDigit(key[..43]) != key) throw InvalidArchive();
            return key;
        }
        catch (ProblemException e) when (e.Code == "archive_mismatch") { throw InvalidArchive(); }
        finally { CryptographicOperations.ZeroMemory(xml); }
    }

    private static ProblemException InvalidArchive() =>
        ProblemException.Conflict("invalid_dispatch_archive", "Confira o arquivo assinado da NFC-e.");
}

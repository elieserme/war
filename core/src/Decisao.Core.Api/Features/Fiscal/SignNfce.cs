using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Signing;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record SignEvent(Guid Id, string Action, string? Reason);

internal static partial class SignNfce
{
    private sealed record Source(SimulationDocument Document, byte[] Body, string Hash, string Cnpj, bool Offline, string? Generation);

    // Creation and signing share the same operation ID namespace, including concurrent offline synchronizations.
    internal static async Task LockOperationAsync(DbWriteTx tx, CallerContext caller, Guid id, bool signing, CancellationToken ct)
    {
        await using var mutex = tx.CreateCommand("select pg_advisory_xact_lock(hashtextextended($1, 65))");
        mutex.Parameters.AddWithValue($"{caller.TenantId}/{caller.CompanyUuid}/{id}");
        await mutex.ExecuteNonQueryAsync(ct);
        await using var check = tx.CreateCommand(signing
            ? "select 1 from nfce_contingency where tenant_id = $1 and company_uuid = $2 and id = $3 and deleted_at is null"
            : "select 1 from nfce_signature where tenant_id = $1 and company_uuid = $2 and id = $3 and deleted_at is null");
        check.Parameters.AddWithValue(caller.TenantId);
        check.Parameters.AddWithValue(caller.CompanyUuid);
        check.Parameters.AddWithValue(id);
        if (await check.ExecuteScalarAsync(ct) != null) throw Conflict();
    }

    internal static async Task<IResult> SignAsync(Guid storeId, Guid id, SignEvent input, HttpContext ctx,
        DbSession db, AppSettings settings, FiscalWorkerClient worker, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        if (!DocumentValidator.IsUuidV7(input.Id) || input.Id.Variant is < 8 or > 11 || input.Reason?.Length > 500)
            throw new ProblemException(422, "invalid_event", "Evento inválido", "Confira o identificador e o motivo.");
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input, AppJsonContext.Default.SignEvent)));
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await LockOperationAsync(tx, caller, input.Id, true, ct);
        var source = await LoadAsync(tx, caller, storeId, id, ct);
        var document = source.Document;

        await using var prior = tx.CreateCommand("""
            select id, document_id, created_by, request_hash, digest, store_id from nfce_signature
            where tenant_id = $1 and company_uuid = $2 and (id = $3 or document_id = $4)
              and deleted_at is null order by (id = $3) desc limit 1
            """);
        prior.Parameters.AddWithValue(caller.TenantId);
        prior.Parameters.AddWithValue(caller.CompanyUuid);
        prior.Parameters.AddWithValue(input.Id);
        prior.Parameters.AddWithValue(id);
        await using (var r = await prior.ExecuteReaderAsync(ct))
        {
            if (await r.ReadAsync(ct))
            {
                if (r.GetGuid(0) != input.Id) throw InvalidTransition();
                if (r.GetGuid(1) != id || r.GetGuid(2) != caller.UserId || r.GetString(3) != hash ||
                    r.GetGuid(5) != storeId) throw Conflict();
                return TypedResults.Ok(document with { Digest = r.GetString(4) });
            }
        }
        if (input.Action != "sign" || source.Offline) throw InvalidTransition();
        // A later backup may be the only remaining copy of an already authorized XML.
        if (source.Generation != settings.SyncGeneration)
            throw ProblemException.Conflict("reservation_review_required",
                "Reserva restaurada. Confira a chave e recupere o XML original antes de prosseguir.");

        await using var sale = tx.CreateCommand("""
            select 1 from sales_order where tenant_id = $1 and company_uuid = $2 and store_id = $3
              and id = $4 and status = 'completed' and deleted_at is null for share
            """);
        EstablishmentProfile.BindStore(sale, caller, storeId);
        sale.Parameters.AddWithValue(document.SaleId);
        if (await sale.ExecuteScalarAsync(ct) == null)
            throw ProblemException.Conflict("source_changed", "A venda não está mais concluída.");

        await using var certificate = tx.CreateCommand("""
            select fingerprint, body from store_certificate
            where tenant_id = $1 and company_uuid = $2 and id = $3 and deleted_at is null
              and valid_from <= now() and valid_until > now() for share
            """);
        EstablishmentProfile.BindStore(certificate, caller, storeId);
        string fingerprint;
        byte[] bundle;
        await using (var r = await certificate.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw ProblemException.Conflict("certificate_missing", "Confira o A1 vigente da loja.");
            fingerprint = r.GetString(0);
            bundle = r.GetFieldValue<byte[]>(1);
        }
        var job = new SigningJob(caller.TenantId, caller.CompanyUuid, storeId, id, input.Id, source.Cnpj,
            fingerprint, bundle, []);
        var signed = await SignSnapshotAsync(job, source, worker, settings, ct);
        document = document with { Digest = signed.Digest };

        await using var insert = tx.CreateCommand("""
            insert into nfce_signature
                (tenant_id,company_uuid,store_id,id,document_id,created_by,created_at,request_hash,fingerprint,digest,body,sync_generation)
            values ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12)
            """);
        EstablishmentProfile.BindStore(insert, caller, storeId);
        insert.Parameters.AddWithValue(input.Id);
        insert.Parameters.AddWithValue(id);
        insert.Parameters.AddWithValue(caller.UserId);
        insert.Parameters.AddWithValue(tx.Now);
        insert.Parameters.AddWithValue(hash);
        insert.Parameters.AddWithValue(fingerprint);
        insert.Parameters.AddWithValue(signed.Digest!);
        insert.Parameters.AddWithValue(signed.Body!);
        insert.Parameters.AddWithValue(settings.SyncGeneration);
        await insert.ExecuteNonQueryAsync(ct);
        await tx.AuditAsync("NfceSignature", input.Id, AuditRevType.Create,
            JsonSerializer.Serialize(document, AppJsonContext.Default.SimulationDocument), ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(document);
    }

    private static async Task<Source> LoadAsync(DbWriteTx tx, CallerContext caller, Guid storeId, Guid id, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select c.sale_id, c.issued_at, c.series_id, f.series, c.number, c.body, c.request_hash,
                   i.cnpj, c.terminal_id is not null, c.sync_generation
            from nfce_contingency c
            join fiscal_series f on (f.tenant_id,f.company_uuid,f.store_id,f.id) =
                (c.tenant_id,c.company_uuid,c.store_id,c.series_id)
            join fiscal_issuer i on (i.tenant_id,i.company_uuid,i.id) = (c.tenant_id,c.company_uuid,c.store_id)
            join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
            where c.tenant_id = $1 and c.company_uuid = $2 and c.store_id = $3 and c.id = $4
              and f.model = 65 and f.environment = 'homologation' and f.deleted_at is null
              and c.deleted_at is null and i.deleted_at is null and s.deleted_at is null
            for update of c for share of s,i
            """);
        EstablishmentProfile.BindStore(cmd, caller, storeId);
        cmd.Parameters.AddWithValue(id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
        var document = new SimulationDocument(id, "65", r.GetGuid(0), "validated", 2, null, null,
            r.GetFieldValue<DateTimeOffset>(1), true, r.GetGuid(2), r.GetInt32(3), r.GetInt32(4));
        return new(document, r.GetFieldValue<byte[]>(5), r.GetString(6), r.GetString(7), r.GetBoolean(8),
            r.IsDBNull(9) ? null : r.GetString(9));
    }

    private static async Task<SigningResult> SignSnapshotAsync(SigningJob job, Source source,
        FiscalWorkerClient worker, AppSettings settings, CancellationToken ct)
    {
        var key = new byte[32];
        byte[] payload = [], input = [], output = [];
        try
        {
            if (!Convert.TryFromBase64String(settings.FiscalA1Key ?? "", key, out var size) || size != key.Length)
                throw Unavailable("fiscal_keyring_unavailable");
            var sealer = new SecretSealer(key);
            var d = source.Document;
            var context = RequestNfce.ArchiveContext(job.TenantId, job.CompanyId, job.StoreId, d.Id, source.Hash);
            payload = sealer.UnsealBytes(source.Body, context);
            var snapshot = ReadSnapshot(source, payload);
            input = ContingencyXml.Central(snapshot);
            var result = await worker.SignAsync(job with { Document = sealer.SealBytes(input, job.InputContext()) }, ct);
            if (result.Error == "certificate_untrusted")
                throw ProblemException.Conflict("certificate_untrusted", "Confira a cadeia do certificado e as listas de revogação.");
            if (result.Error == "invalid_document")
                throw new ProblemException(422, "invalid_document", "XML inválido", "Confira o leiaute fiscal da NFC-e.");
            if (result.Error != null || result.Digest is not { Length: 64 } || result.Body is not { Length: > 28 })
                throw Unavailable("fiscal_worker_error");
            output = sealer.UnsealBytes(result.Body, SigningJob.OutputContext(job.TenantId, job.CompanyId,
                job.StoreId, d.Id, job.EventId, job.Fingerprint, result.Digest));
            if (Convert.ToHexString(SHA256.HashData(output)) != result.Digest) throw Mismatch();
            return result;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { throw Mismatch(); }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(payload);
            CryptographicOperations.ZeroMemory(input);
            CryptographicOperations.ZeroMemory(output);
        }
    }

    private static ProblemException Conflict() => ProblemException.Conflict("event_conflict", "Evento já utilizado.");
    private static ProblemException InvalidTransition() =>
        ProblemException.Conflict("invalid_document_transition", "Documento indisponível para assinatura.");
    private static ProblemException Mismatch() => ProblemException.Conflict("archive_mismatch", "Arquivo fiscal inconsistente.");
    private static ProblemException Unavailable(string code) =>
        ProblemException.Unavailable(code, "Assinatura indisponível", "Confira a configuração do worker fiscal.");
}

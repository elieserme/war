using System.Security.Cryptography;
using System.Text;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Signing;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed class SimulateNfceDispatch(DbSession db, FiscalWorkerClient worker, AppSettings settings)
{
    private sealed record Attempt(SimulationJob Job, int Number, bool Blocked, bool Restored);
    private sealed record Outcome(string Status, string Code, string? Protocol = null);

    public async Task<string> ProcessNextAsync(CallerContext caller, Guid storeId, CancellationToken ct)
    {
        caller.Require("fiscal.issue");
        caller.RequireStoreAccess(storeId);
        var attempt = await ClaimAsync(caller, storeId, ct);
        if (attempt == null) return "idle";
        if (attempt.Blocked) return "review";
        var job = attempt.Job;
        Outcome result;
        try
        {
            var reply = await worker.SimulateAsync(job, ct);
            result = Reconcile(attempt, reply);
        }
        catch (ProblemException e) when (e.Status == 503)
        {
            result = Uncertain(attempt, "exchange_failed");
        }

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var saved = await SaveAsync(tx, caller, attempt, result, ct);
        await tx.CommitAsync(ct);
        return saved ? result.Status : "superseded";
    }

    private static Outcome Reconcile(Attempt attempt, SimulationReply reply)
    {
        var job = attempt.Job;
        if (reply.DocumentId != job.DocumentId || reply.AccessKey != job.AccessKey || reply.Digest != job.Digest)
            return new("review", "archive_mismatch");
        return reply.Code switch
        {
            "100" when reply.Protocol is { Length: 15 or 17 } protocol && protocol.All(char.IsAsciiDigit)
                => new("authorized", "100", protocol),
            "204" or "105" or "exchange_failed" => Uncertain(attempt, reply.Code),
            "101" or "217" => new("review", reply.Code),
            "invalid_archive" => new("review", "archive_mismatch"),
            _ => new("review", "invalid_reply")
        };
    }

    private static Outcome Uncertain(Attempt attempt, string code) =>
        new(attempt.Restored || attempt.Number >= 3 ? "review" : "lookup", code);

    private async Task<Attempt?> ClaimAsync(CallerContext caller, Guid storeId, CancellationToken ct)
    {
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var cmd = tx.CreateCommand("""
            select coalesce(a.body,c.body), coalesce(a.digest,c.digest), c.request_hash, c.sale_id,
                   c.series_id, c.number, a.id, a.fingerprint, d.document_id, d.access_key, d.digest,
                   d.status, d.attempts, o.status, d.sync_generation is distinct from $4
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
            where d.tenant_id = $1 and d.company_uuid = $2 and d.store_id = $3
              and d.status in ('pending','lookup') and d.next_attempt <= now() and d.digest is not null
              and d.protocol is null and d.cancel_status is null
              and f.model = 65 and f.environment = 'homologation' and i.state = 'SP'
              and d.deleted_at is null and c.deleted_at is null and o.deleted_at is null
              and f.deleted_at is null and i.deleted_at is null and s.deleted_at is null
            order by d.next_attempt,d.document_id limit 1 for update of d skip locked
            """);
        EstablishmentProfile.BindStore(cmd, caller, storeId);
        cmd.Parameters.AddWithValue(settings.SyncGeneration);
        SimulationJob job;
        bool restored;
        int number;
        string? failure = null;
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return null;
            job = new(caller.TenantId, caller.CompanyUuid, storeId, r.GetGuid(8), r.GetString(9), r.GetString(10), null);
            number = r.GetInt32(12) + 1;
            restored = r.GetBoolean(14);
            if (r.GetString(11) == "pending" && number == 1)
            {
                if (r.GetString(13) != "completed") failure = "source_changed";
                else if (r.IsDBNull(1) || r.GetString(1) != job.Digest) failure = "archive_mismatch";
                else
                {
                    try
                    {
                        var bytes = SimulationDocuments.OpenArchive(SimulationDocuments.ReadArchive(r), settings,
                            caller, storeId, job.DocumentId);
                        try
                        {
                            if (bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes($"Id=\"NFe{job.AccessKey}\"")) < 0)
                                failure = "archive_mismatch";
                            // A restored pending row may already be authorized. Check its archive locally,
                            // but never give the worker an XML to submit across a generation boundary.
                            else if (!restored)
                                job = job with { Document = NfceContingency.Protect(settings, bytes, job.Context()) };
                        }
                        finally { CryptographicOperations.ZeroMemory(bytes); }
                    }
                    catch (ProblemException e) when (e.Code == "archive_mismatch") { failure = e.Code; }
                }
            }
        }

        // Commit lookup before any I/O. A crash or lost response must never cause a second submission.
        var attempt = new Attempt(job, number, failure != null, restored);
        if (!await SaveAsync(tx, caller, attempt, failure == null ? null : new("review", failure), ct, claiming: true))
            throw ProblemException.Conflict("dispatch_changed", "A fila mudou durante a reserva.");
        await tx.CommitAsync(ct);
        return attempt;
    }

    private static async Task<bool> SaveAsync(DbWriteTx tx, CallerContext caller, Attempt attempt,
        Outcome? result, CancellationToken ct, bool claiming = false)
    {
        // The attempt number fences late responses after the lease expires.
        await using var cmd = tx.CreateCommand("""
            with changed as (
                update nfce_dispatch set status = $5, attempts = $6, code = $7, protocol = $8,
                    checked_at = case when $9 then checked_at else now() end,
                    next_attempt = case when $5 = 'lookup' then now() +
                        case when $9 then interval '60 seconds' else interval '5 seconds' end end
                where tenant_id = $1 and company_uuid = $2 and store_id = $3 and document_id = $4
                  and access_key = $10 and digest = $11 and deleted_at is null and protocol is null
                  and (($9 and attempts = $6 - 1 and status in ('pending','lookup'))
                    or (not $9 and attempts = $6 and status = 'lookup'))
                returning old.status as before_status,old.attempts as before_attempts,old.code as before_code,
                          new.status,new.attempts,new.code,new.next_attempt,new.checked_at
            )
            insert into audit_logs (tenant_id,company_uuid,user_id,entity_name,entity_id,action,old_values,new_values,created_at)
            select $1,$2,$12,'NfceDispatch',$4::uuid::text,'update',
                jsonb_build_object('status',before_status,'attempts',before_attempts,'code',before_code),
                jsonb_build_object('status',status,'attempts',attempts,'code',code,'next_attempt',next_attempt,
                                   'checked_at',checked_at,'simulation',true),now()
            from changed returning new_values::text
            """);
        var job = attempt.Job;
        EstablishmentProfile.BindStore(cmd, caller, job.StoreId);
        cmd.Parameters.AddWithValue(job.DocumentId);
        cmd.Parameters.AddWithValue(result?.Status ?? "lookup");
        cmd.Parameters.AddWithValue(attempt.Number);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)result?.Code ?? DBNull.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)result?.Protocol ?? DBNull.Value);
        cmd.Parameters.AddWithValue(claiming);
        cmd.Parameters.AddWithValue(job.AccessKey);
        cmd.Parameters.AddWithValue(job.Digest);
        cmd.Parameters.AddWithValue(caller.UserId);
        if (await cmd.ExecuteScalarAsync(ct) is not string snapshot) return false;
        await tx.AuditAsync("NfceDispatch", job.DocumentId, AuditRevType.Update, snapshot, ct);
        return true;
    }
}

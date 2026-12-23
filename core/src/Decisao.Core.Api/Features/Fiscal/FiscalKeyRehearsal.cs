using System.Security.Cryptography;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Signing;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed class FiscalKeyRehearsal(DbSession db)
{
    private sealed record Envelope(Guid Id, string Entity, byte[] Body, byte[] Context);

    public async Task<int> RunAsync(CallerContext caller, Guid store, string current, string? replacement, CancellationToken ct)
    {
        caller.Require("fiscal.manage");
        caller.RequireStoreAccess(store);
        var source = new byte[32];
        var target = new byte[32];
        try
        {
            if (!Convert.TryFromBase64String(current, source, out var size) || size != source.Length ||
                replacement != null && (!Convert.TryFromBase64String(replacement, target, out size) ||
                    size != target.Length || CryptographicOperations.FixedTimeEquals(source, target)))
                throw Failure();

            var reader = new SecretSealer(source);
            var writer = replacement == null ? null : new SecretSealer(target);
            await using var tx = await db.BeginWriteAsync(caller, ct);
            await using var mutex = tx.CreateCommand("""
                select cnpj from fiscal_issuer where tenant_id = $1 and company_uuid = $2 and id = $3
                    and deleted_at is null for update
                """);
            EstablishmentProfile.BindStore(mutex, caller, store);
            if (await mutex.ExecuteScalarAsync(ct) is not string cnpj) throw ProblemException.NotFound();

            var count = 0;
            foreach (var table in new[] { "store_certificate", "nfce_contingency", "nfce_signature" })
            {
                Guid? after = null;
                while (true)
                {
                    var batch = await ReadAsync(tx, caller, store, cnpj, table, after, ct);
                    if (batch.Count == 0) break;
                    foreach (var row in batch)
                    {
                        var clear = reader.UnsealBytes(row.Body, row.Context);
                        try
                        {
                            if (writer != null)
                            {
                                var body = writer.SealBytes(clear, row.Context);
                                await SaveAsync(tx, caller, store, table, row, body, ct);
                            }
                        }
                        finally { CryptographicOperations.ZeroMemory(clear); }
                        count++;
                        after = row.Id;
                    }
                }
            }
            if (writer != null) await tx.CommitAsync(ct);
            return count;
        }
        catch (CryptographicException) { throw Failure(); }
        finally
        {
            CryptographicOperations.ZeroMemory(source);
            CryptographicOperations.ZeroMemory(target);
        }
    }

    private static ProblemException Failure() =>
        new(503, "fiscal_key_check_failed", "Chave fiscal indisponível", "Confira as chaves e os arquivos fiscais.");

    // Include historical rows. They must remain readable after the old key is retired.
    private static async Task<List<Envelope>> ReadAsync(DbWriteTx tx, CallerContext caller, Guid store,
        string cnpj, string table, Guid? after, CancellationToken ct)
    {
        var columns = table switch
        {
            "store_certificate" => "fingerprint",
            "nfce_contingency" => "request_hash, digest",
            "nfce_signature" => "fingerprint, digest, document_id",
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };
        var scope = table == "store_certificate" ? "id" : "store_id";
        await using var cmd = tx.CreateCommand($"""
            select id, body, {columns} from {table}
            where tenant_id = $1 and company_uuid = $2 and {scope} = $3
                and ($4::uuid is null or id > $4)
            order by id limit 16 for update
            """);
        EstablishmentProfile.BindStore(cmd, caller, store);
        cmd.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Uuid, (object?)after ?? DBNull.Value);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var result = new List<Envelope>();
        while (await r.ReadAsync(ct))
        {
            var id = r.GetGuid(0);
            var value = r.GetString(2);
            var (entity, context) = table switch
            {
                "store_certificate" => ("StoreCertificate", SigningJob.CertificateContext(caller.TenantId,
                    caller.CompanyUuid, store, cnpj, value)),
                "nfce_contingency" when r.IsDBNull(3) => ("NfceRequest", RequestNfce.ArchiveContext(
                    caller.TenantId, caller.CompanyUuid, store, id, value)),
                "nfce_contingency" => ("NfceContingency", NfceContingency.ArchiveContext(caller, store, id, r.GetString(3))),
                _ => ("NfceSignature", SigningJob.OutputContext(caller.TenantId, caller.CompanyUuid, store,
                    r.GetGuid(4), id, value, r.GetString(3)))
            };
            result.Add(new(id, entity, r.GetFieldValue<byte[]>(1), context));
        }
        return result;
    }

    private static async Task SaveAsync(DbWriteTx tx, CallerContext caller, Guid store, string table,
        Envelope row, byte[] body, CancellationToken ct)
    {
        var scope = table == "store_certificate" ? "id" : "store_id";
        await using var cmd = tx.CreateCommand($"""
            update {table} set body = $5 where tenant_id = $1 and company_uuid = $2 and {scope} = $3 and id = $4
            """);
        EstablishmentProfile.BindStore(cmd, caller, store);
        cmd.Parameters.AddWithValue(row.Id);
        cmd.Parameters.AddWithValue(body);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw Failure();
        await tx.AuditAsync(row.Entity, row.Id, AuditRevType.Update, """{"keyRotated":true}""", ct);
    }
}

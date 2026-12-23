using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Signing;

namespace Decisao.Core.Api.Features.Fiscal;

internal static partial class SignNfce
{
    private static NfceSnapshot ReadSnapshot(Source source, byte[] payload)
    {
        var d = source.Document;
        var snapshot = JsonSerializer.Deserialize(payload, AppJsonContext.Default.NfceSnapshot);
        if (snapshot?.Request.Id != d.Id || snapshot.Request.SaleId != d.SaleId || snapshot.Request.SeriesId != d.SeriesId ||
            snapshot.Number != d.Number || snapshot.Issuer.Series != d.Series || snapshot.Issuer.Cnpj != source.Cnpj ||
            snapshot.IssuedAt != d.CreatedAt || source.Hash != Convert.ToHexString(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(snapshot.Request, AppJsonContext.Default.NfceRequest))))
            throw Mismatch();
        return snapshot;
    }

    internal static async Task<string> CheckReservationAsync(CallerContext caller, Guid store, Guid id,
        DbSession db, AppSettings settings, FiscalWorkerClient worker, CancellationToken ct)
    {
        caller.Require("fiscal.manage");
        caller.RequireStoreAccess(store);
        Source source;
        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            source = await LoadAsync(tx, caller, store, id, ct);
            if (source.Offline) throw InvalidTransition();
            await using var signed = tx.CreateCommand("""
                select 1 from nfce_signature where tenant_id = $1 and company_uuid = $2 and store_id = $3
                    and document_id = $4 and deleted_at is null
                """);
            EstablishmentProfile.BindStore(signed, caller, store);
            signed.Parameters.AddWithValue(id);
            if (await signed.ExecuteScalarAsync(ct) != null) throw InvalidTransition();
            await tx.CommitAsync(ct);
        }

        var key = new byte[32];
        byte[] payload = [];
        string accessKey;
        try
        {
            if (!Convert.TryFromBase64String(settings.FiscalA1Key ?? "", key, out var size) || size != key.Length)
                throw Unavailable("fiscal_keyring_unavailable");
            var context = RequestNfce.ArchiveContext(caller.TenantId, caller.CompanyUuid, store, id, source.Hash);
            payload = new SecretSealer(key).UnsealBytes(source.Body, context);
            accessKey = ContingencyXml.ReservedKey(ReadSnapshot(source, payload));
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { throw Mismatch(); }
        finally
        {
            CryptographicOperations.ZeroMemory(payload);
            CryptographicOperations.ZeroMemory(key);
        }

        // Without the original XML its digest cannot be checked. Report evidence only.
        var reply = await worker.SimulateAsync(new SimulationJob(caller.TenantId, caller.CompanyUuid,
            store, id, accessKey, "", null), ct);
        if (reply.DocumentId != id || reply.AccessKey != accessKey) throw Mismatch();
        static bool Protocol(string? value) => value is { Length: 15 or 17 } && value.All(char.IsAsciiDigit);
        return reply.Code switch
        {
            "217" => "unknown_review",
            "100" when Protocol(reply.Protocol) && reply.CancelProtocol == null => "authorized_missing_xml",
            "101" when Protocol(reply.Protocol) && Protocol(reply.CancelProtocol) => "cancelled_missing_xml",
            _ => throw Unavailable("fiscal_worker_error")
        };
    }
}

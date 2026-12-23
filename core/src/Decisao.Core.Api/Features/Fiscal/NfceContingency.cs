using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record ContingencyPeriod(DateTimeOffset EnteredAt, string Reason);
public sealed record ContingencyAddress(string Name, string Number, string District, string City, string Municipality, string Zip);
public sealed record ContingencyPayment(Guid PaymentId, string? PixType, int? Integration, string? AcquirerCnpj);
public sealed record ContingencyInput(Guid Id, Guid SaleId, Guid SeriesId, Guid TerminalId, int Revision, int Number,
    string NumericCode, DateTimeOffset IssuedAt, ContingencyPeriod Contingency, ContingencyAddress IssuerAddress,
    string SignedXml, ContingencyPayment[]? Payments, string? Digest);
public sealed record ContingencyReceipt(Guid Id, Guid SaleId, string Digest, string Status);
public sealed record TerminalIssuer(int Series, int LastNumber, string Cnpj, string LegalName, string Municipality,
    string StateRegistration, string Regime, int Revision, string? Fingerprint);

internal static class NfceContingency
{
    internal static ProblemException Mismatch() =>
        ProblemException.Conflict("offline_archive_mismatch", "A nota assinada diverge dos dados da venda ou do terminal.");

    internal static async Task<IResult> AcceptAsync(Guid storeId, ContingencyInput note, HttpContext ctx, DbSession db,
        AppSettings settings, FiscalWorkerClient worker, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        caller.RequireStoreAccess(storeId);
        caller.Require("sales.offline");
        ctx.Response.Headers.CacheControl = "no-store";
        Validate(note);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(note.SignedXml)));
        if (note.Digest != null && note.Digest != digest) throw Mismatch();
        var receipt = new ContingencyReceipt(note.Id, note.SaleId, digest, "validated");
        var payload = JsonSerializer.SerializeToUtf8Bytes(note with { Digest = digest }, AppJsonContext.Default.ContingencyInput);
        var hash = Convert.ToHexString(SHA256.HashData(payload));
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await SignNfce.LockOperationAsync(tx, caller, note.Id, false, ct);
        var issuer = await LockTerminalAsync(tx, caller, storeId, note, ct);

        // Replays use the committed archive, even after a new issuer revision or certificate rotation.
        await using var prior = tx.CreateCommand("""
            select id, sale_id, store_id, created_by, request_hash from nfce_contingency
            where tenant_id = $1 and company_uuid = $2 and deleted_at is null
              and (id = $3 or sale_id = $4 or (series_id = $5 and number = $6))
            order by (id = $3) desc limit 1
            """);
        prior.Parameters.AddWithValue(caller.TenantId);
        prior.Parameters.AddWithValue(caller.CompanyUuid);
        prior.Parameters.AddWithValue(note.Id);
        prior.Parameters.AddWithValue(note.SaleId);
        prior.Parameters.AddWithValue(note.SeriesId);
        prior.Parameters.AddWithValue(note.Number);
        await using (var r = await prior.ExecuteReaderAsync(ct))
        {
            if (await r.ReadAsync(ct))
            {
                if (r.GetGuid(2) != storeId || r.GetGuid(3) != caller.UserId) throw ProblemException.NotFound();
                if (r.GetGuid(0) == note.Id)
                {
                    if (r.GetString(4) != hash) throw Mismatch();
                    return TypedResults.Ok(receipt);
                }
                if (r.GetGuid(1) == note.SaleId)
                    throw ProblemException.Conflict("source_already_linked", "Venda já vinculada a uma nota.");
                throw ProblemException.Conflict("offline_number_conflict", "Número já recebido para a série.");
            }
        }

        if (string.IsNullOrWhiteSpace(issuer.StateRegistration) || issuer.Revision != note.Revision || issuer.Municipality != note.IssuerAddress.Municipality)
            throw ContingencySale.Invalid();
        if (issuer.Fingerprint is null)
            throw ProblemException.Conflict("certificate_mismatch", "Confira o certificado da loja na data de emissão.");
        var sale = await ContingencySale.LoadAsync(tx, caller, storeId, note, ct);
        var certificate = ContingencyXml.Verify(note, issuer, sale);
        var verdict = await worker.CheckCertificateAsync(new(certificate, note.IssuedAt), ct);
        if (!verdict.Trusted)
            throw ProblemException.Conflict("certificate_untrusted", "Confira a cadeia do certificado e as listas de revogação.");
        var context = ArchiveContext(caller, storeId, note.Id, digest);
        var body = Protect(settings, payload, context);

        await using var insert = tx.CreateCommand("""
            insert into nfce_contingency
              (tenant_id,company_uuid,store_id,id,sale_id,series_id,terminal_id,number,issued_at,digest,request_hash,body,created_by,created_at)
            values ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14) on conflict do nothing
            """);
        EstablishmentProfile.BindStore(insert, caller, storeId);
        insert.Parameters.AddWithValue(note.Id);
        insert.Parameters.AddWithValue(note.SaleId);
        insert.Parameters.AddWithValue(note.SeriesId);
        insert.Parameters.AddWithValue(note.TerminalId);
        insert.Parameters.AddWithValue(note.Number);
        insert.Parameters.AddWithValue(note.IssuedAt.ToUniversalTime());
        insert.Parameters.AddWithValue(digest);
        insert.Parameters.AddWithValue(hash);
        insert.Parameters.AddWithValue(body);
        insert.Parameters.AddWithValue(caller.UserId);
        insert.Parameters.AddWithValue(tx.Now);
        if (await insert.ExecuteNonQueryAsync(ct) != 1)
            throw ProblemException.Conflict("document_conflict", "Documento ou venda já registrado.");
        await tx.AuditAsync("NfceContingency", note.Id, AuditRevType.Create,
            JsonSerializer.Serialize(receipt, AppJsonContext.Default.ContingencyReceipt), ct);

        // Terminals poll the dispatch directly after acceptance, without a separate queue request.
        await QueueNfce.EnsureAsync(tx, caller, storeId, note.Id, settings, ct, newContingency: true);

        // Offline devices can reconnect out of order. Unseen lower numbers fill gaps without moving the counter back.
        if (note.Number > issuer.LastNumber)
            await AdvanceAsync(tx, caller, storeId, note.SeriesId, note.TerminalId, issuer.Series, note.Number, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Json(receipt, AppJsonContext.Default.ContingencyReceipt, statusCode: 201);
    }

    internal static byte[] Protect(AppSettings settings, byte[] payload, byte[] context)
    {
        var key = new byte[32];
        try
        {
            if (!Convert.TryFromBase64String(settings.FiscalA1Key ?? "", key, out var size) || size != 32)
                throw new ProblemException(503, "fiscal_keyring_unavailable", "Chave indisponível", "Confira a chave fiscal.");
            return new SecretSealer(key).SealBytes(payload, context);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal static async Task AdvanceAsync(DbWriteTx tx, CallerContext caller, Guid storeId, Guid seriesId,
        Guid? terminalId, int series, int number, CancellationToken ct)
    {
        await using var update = tx.CreateCommand("""
            update fiscal_series set last_number = $5 where tenant_id = $1 and company_uuid = $2 and store_id = $3
              and id = $4 and terminal_id is not distinct from $6 and deleted_at is null
            """);
        EstablishmentProfile.BindStore(update, caller, storeId);
        update.Parameters.AddWithValue(seriesId);
        update.Parameters.AddWithValue(number);
        update.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Uuid, (object?)terminalId ?? DBNull.Value);
        if (await update.ExecuteNonQueryAsync(ct) != 1) throw Mismatch();
        var view = new FiscalSeriesView(seriesId, "homologation", 65, series, terminalId, number);
        await tx.AuditAsync("FiscalSeries", view.Id, AuditRevType.Update,
            JsonSerializer.Serialize(view, AppJsonContext.Default.FiscalSeriesView), ct);
    }

    private static async Task<TerminalIssuer> LockTerminalAsync(DbWriteTx tx, CallerContext caller, Guid storeId,
        ContingencyInput note, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select f.series, f.last_number, i.cnpj, c.legal_name, i.municipality, i.state_registration, i.regime,
                   i.revision, a.fingerprint, d.user_id, d.revoked_at
            from fiscal_series f
            join store s on (s.tenant_id,s.company_uuid,s.id) = (f.tenant_id,f.company_uuid,f.store_id)
            join fiscal_issuer i on (i.tenant_id,i.company_uuid,i.id) = (s.tenant_id,s.company_uuid,s.id)
            join company c on (c.tenant_id,c.company_uuid) = (f.tenant_id,f.company_uuid)
            join sync_device d on (d.tenant_id,d.company_uuid,d.id) = (f.tenant_id,f.company_uuid,f.terminal_id)
            left join store_certificate a on (a.tenant_id,a.company_uuid,a.id) = (i.tenant_id,i.company_uuid,i.id)
                and a.deleted_at is null and a.valid_from <= $6 and a.valid_until > $6
            where f.tenant_id = $1 and f.company_uuid = $2 and f.store_id = $3 and f.id = $4 and f.terminal_id = $5
              and f.model = 65 and f.environment = 'homologation' and f.deleted_at is null and s.deleted_at is null
              and d.deleted_at is null and i.deleted_at is null and c.deleted_at is null
            for update of f for share of s, i, d
            """);
        EstablishmentProfile.BindStore(cmd, caller, storeId);
        cmd.Parameters.AddWithValue(note.SeriesId);
        cmd.Parameters.AddWithValue(note.TerminalId);
        cmd.Parameters.AddWithValue(note.IssuedAt.ToUniversalTime());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
        if (r.GetGuid(9) != caller.UserId) throw ProblemException.Conflict("device_conflict", "Terminal de outra conta.");
        if (!r.IsDBNull(10)) throw ProblemException.Unauthorized("device_revoked", "Terminal revogado.");
        return new(r.GetInt32(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetString(4),
            r.IsDBNull(5) ? "" : r.GetString(5), r.GetString(6), r.GetInt32(7), r.IsDBNull(8) ? null : r.GetString(8));
    }

    internal static byte[] ArchiveContext(CallerContext caller, Guid storeId, Guid id, string digest) =>
        Encoding.UTF8.GetBytes($"nfce/v1/{caller.TenantId}/{caller.CompanyUuid}/{storeId}/{id}/{digest}");

    private static void Validate(ContingencyInput n)
    {
        static bool Text(string? s, int max) => !string.IsNullOrWhiteSpace(s) && s.Length <= max &&
            s == s.Trim() && !s.Any(char.IsControl);
        if (!DocumentValidator.IsUuidV7(n.Id) || !DocumentValidator.IsUuidV7(n.SaleId) ||
            !DocumentValidator.IsUuidV7(n.SeriesId) || !DocumentValidator.IsUuidV7(n.TerminalId) ||
            n.Revision < 1 || n.Number is < 1 or > 999999999 || n.NumericCode is not { Length: 8 } ||
            !n.NumericCode.All(char.IsAsciiDigit) || int.Parse(n.NumericCode) == n.Number ||
            n.IssuedAt.Offset != TimeSpan.FromHours(-3) || n.IssuedAt > DateTimeOffset.UtcNow.AddMinutes(5) ||
            n.Contingency is not { } c || c.EnteredAt == default || c.EnteredAt > n.IssuedAt ||
            !Text(c.Reason, 256) || c.Reason.Length < 15 || n.SignedXml is not { Length: > 0 and <= 1000000 } ||
            n.IssuerAddress is not { } a || !Text(a.Name, 60) || !Text(a.Number, 60) || !Text(a.District, 60) ||
            !Text(a.City, 60) || a.Zip is not { Length: 8 } || !a.Zip.All(char.IsAsciiDigit) || a.Zip == "00000000" ||
            n.Payments is { Length: > 50 } || n.Payments?.Any(p => p == null) == true)
            throw new ProblemException(422, "invalid_contingency", "Contingência inválida", "Confira o conteúdo da NFC-e.");
    }
}

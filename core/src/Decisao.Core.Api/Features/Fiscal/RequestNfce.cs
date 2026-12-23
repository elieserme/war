using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record NfceRequest(Guid Id, Guid SaleId, string Model, Guid SeriesId, string Destination,
    string Recipient, NfceLayout Nfe, Guid? ServiceOrderId, string? Municipality);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NfceLayout(ContingencyAddress IssuerAddress, ContingencyPayment[]? Payments);

public sealed record NfceSnapshot(NfceRequest Request, TerminalIssuer Issuer, ContingencySale Sale,
    int Number, string NumericCode, DateTimeOffset IssuedAt);

internal static class RequestNfce
{
    internal static byte[] ArchiveContext(Guid tenant, Guid company, Guid store, Guid id, string hash) =>
        Encoding.UTF8.GetBytes($"nfce/request/v1/{tenant}/{company}/{store}/{id}/{hash}");

    internal static async Task<IResult> CreateAsync(Guid storeId, NfceRequest input, HttpContext ctx,
        DbSession db, AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        if (!DocumentValidator.IsUuidV7(input.Id) || input.Id.Variant is < 8 or > 11 ||
            input.SaleId == Guid.Empty || input.ServiceOrderId != null || input.Model != "65")
            throw Invalid("invalid_document");
        if (input.SeriesId == Guid.Empty || input.Destination != "SP" || input.Recipient != "consumer" ||
            input.Municipality != null) throw Invalid("invalid_document_context");
        if (input.Nfe?.IssuerAddress is not { } address || !ValidAddress(address))
            throw Invalid("unsupported_nfe_context");
        if (input.Nfe.Payments is { Length: > 50 } || input.Nfe.Payments?.Any(p => p == null) == true)
            throw Invalid("unsupported_nfe_payment");

        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(input,
            AppJsonContext.Default.NfceRequest)));
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await SignNfce.LockOperationAsync(tx, caller, input.Id, false, ct);
        var (issuer, issuerGeneration, companyGeneration) = await LockSeriesAsync(tx, caller, storeId, input.SeriesId, ct);
        var prior = await PriorAsync(tx, caller, storeId, input, hash, issuer.Series, ct);
        if (prior != null) return TypedResults.Ok(prior);
        if (issuerGeneration != settings.SyncGeneration || companyGeneration != settings.SyncGeneration)
            throw ProblemException.Conflict("numbering_review_required",
                "Confira as vendas e a numeração do emitente antes de reservar outra NFC-e.");

        if (issuer.StateRegistration.Length == 0) throw Invalid("unsupported_nfe_context");
        if (address.Municipality != issuer.Municipality) throw Invalid("invalid_nfe_municipality");
        if (issuer.LastNumber >= 999999999)
            throw ProblemException.Conflict("series_exhausted", "Numeração da série esgotada.");
        var sale = await CaptureAsync(tx, caller, storeId, input, issuer.Revision, ct);
        var number = issuer.LastNumber + 1;
        var numeric = RandomNumberGenerator.GetInt32(10000000, 100000000);
        while (numeric == number) numeric = RandomNumberGenerator.GetInt32(10000000, 100000000);
        // PostgreSQL timestamps have microsecond precision. Replays must return the same instant.
        var issued = tx.Now.AddTicks(-(tx.Now.Ticks % 10));
        var snapshot = new NfceSnapshot(input, issuer, sale, number,
            numeric.ToString(System.Globalization.CultureInfo.InvariantCulture), issued);
        var payload = JsonSerializer.SerializeToUtf8Bytes(snapshot, AppJsonContext.Default.NfceSnapshot);
        var context = ArchiveContext(caller.TenantId, caller.CompanyUuid, storeId, input.Id, hash);
        byte[] body;
        try { body = NfceContingency.Protect(settings, payload, context); }
        finally { CryptographicOperations.ZeroMemory(payload); }

        await using var insert = tx.CreateCommand("""
            insert into nfce_contingency
                (tenant_id,company_uuid,store_id,id,sale_id,series_id,number,issued_at,request_hash,body,created_by,created_at,sync_generation)
            values ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$8,$12) on conflict do nothing
            """);
        EstablishmentProfile.BindStore(insert, caller, storeId);
        insert.Parameters.AddWithValue(input.Id);
        insert.Parameters.AddWithValue(input.SaleId);
        insert.Parameters.AddWithValue(input.SeriesId);
        insert.Parameters.AddWithValue(number);
        insert.Parameters.AddWithValue(issued);
        insert.Parameters.AddWithValue(hash);
        insert.Parameters.AddWithValue(body);
        insert.Parameters.AddWithValue(caller.UserId);
        insert.Parameters.AddWithValue(settings.SyncGeneration);
        if (await insert.ExecuteNonQueryAsync(ct) == 0)
        {
            // A document on another series can win the unique sale or document constraint.
            await PriorAsync(tx, caller, storeId, input, hash, issuer.Series, ct);
            throw Conflict();
        }
        var document = Summary(input, issuer.Series, number, issued);
        await tx.AuditAsync("NfceRequest", input.Id, AuditRevType.Create,
            JsonSerializer.Serialize(document, AppJsonContext.Default.SimulationDocument), ct);
        await NfceContingency.AdvanceAsync(tx, caller, storeId, input.SeriesId, null, issuer.Series, number, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Json(document, AppJsonContext.Default.SimulationDocument, statusCode: 201);
    }

    private static async Task<(TerminalIssuer Issuer, string? IssuerGeneration, string? CompanyGeneration)>
        LockSeriesAsync(DbWriteTx tx, CallerContext caller, Guid storeId, Guid seriesId, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select i.cnpj, c.legal_name, i.municipality, i.state_registration, i.regime, i.revision,
                   f.series, f.last_number, i.sync_generation, c.sync_generation
            from fiscal_issuer i
            join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
            join company c on (c.tenant_id,c.company_uuid) = (i.tenant_id,i.company_uuid)
            left join lateral (
                select series, last_number from fiscal_series
                where tenant_id = $1 and company_uuid = $2 and store_id = $3 and id = $4
                  and model = 65 and environment = 'homologation' and terminal_id is null and deleted_at is null
                for update
            ) f on true
            where i.tenant_id = $1 and i.company_uuid = $2 and i.id = $3 and i.state = 'SP'
              and i.deleted_at is null and s.deleted_at is null and c.deleted_at is null
            for share of i, s
            """);
        EstablishmentProfile.BindStore(cmd, caller, storeId);
        cmd.Parameters.AddWithValue(seriesId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
        if (r.IsDBNull(6)) throw Invalid("invalid_series");
        return (new TerminalIssuer(r.GetInt32(6), r.GetInt32(7), r.GetString(0), r.GetString(1), r.GetString(2),
            r.IsDBNull(3) ? "" : r.GetString(3), r.GetString(4), r.GetInt32(5), null),
            r.IsDBNull(8) ? null : r.GetString(8), r.IsDBNull(9) ? null : r.GetString(9));
    }

    private static async Task<SimulationDocument?> PriorAsync(DbWriteTx tx, CallerContext caller, Guid storeId,
        NfceRequest input, string hash, int series, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select c.id, c.store_id, c.request_hash, c.number, c.issued_at, c.terminal_id, c.created_by, a.digest
            from nfce_contingency c
            left join nfce_signature a on (a.tenant_id,a.company_uuid,a.store_id,a.document_id) =
                (c.tenant_id,c.company_uuid,c.store_id,c.id) and a.deleted_at is null
            where c.tenant_id = $1 and c.company_uuid = $2 and c.deleted_at is null
              and (c.id = $3 or c.sale_id = $4) order by (c.id = $3) desc limit 1
            """);
        cmd.Parameters.AddWithValue(caller.TenantId);
        cmd.Parameters.AddWithValue(caller.CompanyUuid);
        cmd.Parameters.AddWithValue(input.Id);
        cmd.Parameters.AddWithValue(input.SaleId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        if (r.GetGuid(1) != storeId) throw ProblemException.NotFound();
        if (r.GetGuid(0) != input.Id)
            throw ProblemException.Conflict("source_already_linked", "Venda já vinculada a uma nota.");
        if (r.GetGuid(6) != caller.UserId) throw ProblemException.NotFound();
        if (!r.IsDBNull(5) || r.GetString(2) != hash) throw Conflict();
        var doc = Summary(input, series, r.GetInt32(3), r.GetFieldValue<DateTimeOffset>(4));
        return r.IsDBNull(7) ? doc : doc with { Status = "validated", Revision = 2, Digest = r.GetString(7) };
    }

    private static async Task<ContingencySale> CaptureAsync(DbWriteTx tx, CallerContext caller, Guid storeId,
        NfceRequest input, int revision, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("""
            select coalesce(o.customer_document,''), o.total, o.general_discount_amount, o.issue_date,
                   o.channel = 'counter' and o.offline_at is null,
                   o.channel in ('desktop','mobile') and o.offline_at is not null and o.seller_id = $5,
                   o.status = 'completed' and o.service_order_id is null and o.freight_amount = 0
                   and o.other_amount = 0 and o.total > 0 and not exists (
                       select 1 from fiscal_document d where d.tenant_id = $1 and d.company_uuid = $2
                         and d.source_type = 'sales_order' and d.source_id = $4 and d.environment = 'homologacao'
                         and d.kind in ('nfe','nfce') and d.status not in ('cancelled','rejected','error')
                         and d.deleted_at is null)
            from sales_order o
            where o.tenant_id = $1 and o.company_uuid = $2 and o.store_id = $3 and o.id = $4
              and o.deleted_at is null for update of o
            """);
        EstablishmentProfile.BindStore(cmd, caller, storeId);
        cmd.Parameters.AddWithValue(input.SaleId);
        cmd.Parameters.AddWithValue(caller.UserId);
        string cpf;
        decimal total, general;
        var day = BusinessDate.At(tx.Now);
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
            if (!r.GetBoolean(6)) throw ProblemException.Conflict("unsupported_sale", "Confira a venda concluída.");
            if (!r.GetBoolean(4) && (r.IsDBNull(5) || !r.GetBoolean(5) || !caller.Can("sales.offline")))
                throw Invalid("unsupported_nfe_context");
            if (r.GetFieldValue<DateOnly>(3) != day) throw Invalid("unsupported_nfe_issueDate");
            cpf = r.GetString(0);
            if (cpf.Length > 0 && !DocumentValidator.IsValidCpf(cpf)) throw Invalid("invalid_nfe_buyer_or_transport");
            total = r.GetDecimal(1);
            general = r.GetDecimal(2);
        }
        try
        {
            return await ContingencySale.CaptureAsync(tx, caller, storeId, input.SaleId, day, revision,
                cpf, total, general, input.Nfe.Payments, ct, central: true);
        }
        catch (ProblemException ex) when (ex.Code == "offline_source_mismatch")
        {
            throw ProblemException.Conflict("unsupported_sale", "Confira os produtos, totais e regras fiscais da venda.");
        }
    }

    private static bool ValidAddress(ContingencyAddress a)
    {
        static bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max &&
            value.Trim() == value && !value.Any(char.IsControl);
        return Text(a.Name, 60) && Text(a.Number, 60) && Text(a.City, 60) && Text(a.District, 60) &&
            a.Zip is { Length: 8 } && a.Zip != "00000000" && a.Zip.All(char.IsAsciiDigit);
    }

    private static SimulationDocument Summary(NfceRequest input, int series, int number, DateTimeOffset issued) =>
        new(input.Id, "65", input.SaleId, "requested", 1, null, null, issued, true, input.SeriesId, series, number);

    private static ProblemException Conflict() =>
        ProblemException.Conflict("document_conflict", "Identificador de documento já utilizado.");

    private static ProblemException Invalid(string code) =>
        new(422, code, "NFC-e inválida", "Confira os dados da venda, da série e do emitente.");
}

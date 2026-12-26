using System.Data.Common;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformFiscalLogic
{
    public static async Task<JsonObject> RefreshDocumentAsync(
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        LocalNfseService nfse,
        PlatformCaller caller,
        Guid docId,
        CancellationToken ct)
    {
        var doc = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var cmd = conn.Sql("""
                select status, company_id, invoice_number, customer_name, amount
                from platform_fiscal_document
                where id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([docId], cancellationToken: tok);
            if (!await r.ReadAsync(tok))
                throw ProblemException.NotFound("Documento fiscal não encontrado.");
            return (
                Status: r.GetString(0),
                CompanyId: r.GetString(1),
                InvoiceNumber: r.GetInt64(2),
                CustomerName: r.IsDBNull(3) ? "Tomador" : r.GetString(3),
                Amount: r.GetDecimal(4));
        }, ct);

        if (doc.Status == "pending")
        {
            var settings = await db.ReadGlobalAsync((conn, tok) => LoadSettingsAsync(conn, null, tok), ct);
            await ProcessMunicipalNfseAsync(
                db, sealer, storage, nfse, docId, caller.AccountId,
                settings, doc.InvoiceNumber, doc.CompanyId, doc.CustomerName,
                $"Fatura {doc.InvoiceNumber} — {DefaultDescription}", doc.Amount, ct, queryOnly: true);
        }

        return await db.ReadGlobalAsync((conn, tok) => LoadDocumentViewAsync(conn, docId, tok), ct);
    }

    private static async Task ProcessMunicipalNfseAsync(
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        LocalNfseService nfse,
        Guid docId,
        Guid actorId,
        SettingsRow settings,
        long invoiceNumber,
        string customerCnpj,
        string customerName,
        string serviceDescription,
        decimal amount,
        CancellationToken ct, bool queryOnly = false)
    {
        var rawSealed = await storage.ReadAsync(CertificateStorageKey, ct);
        if (rawSealed is null || string.IsNullOrEmpty(settings.CityIbgeCode) || !int.TryParse(settings.CityIbgeCode, out var ibge))
            return;

        SealedCertificatePayload? certPayload;
        try
        {
            var unsealed = sealer.UnsealString(Encoding.UTF8.GetString(rawSealed));
            certPayload = JsonSerializer.Deserialize(unsealed, AppJsonContext.Default.SealedCertificatePayload);
        }
        catch
        {
            return;
        }
        if (certPayload is null)
            return;

        byte[] pfxBytes;
        try { pfxBytes = Convert.FromBase64String(certPayload.PfxBase64); } catch { return; }

        var result = queryOnly
            ? await nfse.ExecuteAsync(new("query", ibge, settings.NfseEnvironment == "producao",
                pfxBytes, certPayload.Password, (int)(invoiceNumber % int.MaxValue), "1"), ct)
            : await nfse.EmitMunicipalNfseAsync(
            ibgeCode: ibge,
            production: settings.NfseEnvironment == "producao",
            pfxBytes: pfxBytes,
            pfxPassword: certPayload.Password,
            rpsNumber: (int)(invoiceNumber % int.MaxValue),
            rpsSeries: "1",
            providerCnpj: settings.Cnpj ?? string.Empty,
            providerIm: settings.MunicipalRegistration ?? string.Empty,
            customerDocument: customerCnpj,
            customerName: customerName,
            serviceCode: settings.NfseNationalCode ?? "01.05",
            serviceDescription: serviceDescription,
            amount: amount,
            issRate: settings.NfseIssRate ?? 0m,
            ct: ct);

        string? xmlPath = null;
        if (!string.IsNullOrWhiteSpace(result.Xml))
        {
            xmlPath = $"platform/fiscal/nfse/{docId}.xml";
            await storage.PutAsync(xmlPath, Encoding.UTF8.GetBytes(result.Xml), "application/xml", "private, max-age=86400", ct);
        }

        var msgsArr = new JsonArray();
        foreach (var m in result.Messages)
        {
            msgsArr.Add((JsonNode)new JsonObject
            {
                ["code"] = m.Code,
                ["description"] = m.Message,
                ["correction"] = null
            });
        }

        var now = DateTimeOffset.UtcNow;
        await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var upd = conn.Sql("""
                update platform_fiscal_document
                set status = $1,
                    number = coalesce($2, number),
                    verification_code = coalesce($3, verification_code),
                    xml_path = coalesce($4, xml_path),
                    messages = $5,
                    issued_at = case when $1 = 'authorized' then coalesce(issued_at, $6) else issued_at end,
                    authorized_at = case when $1 = 'authorized' then $6 else authorized_at end,
                    next_check_at = case when $1 = 'pending' then $6 + interval '5 minutes' else null end,
                    updated_at = $6,
                    updated_by = $7
                where id = $8 and status = 'pending'
                """, tx);
            await upd.ExecuteAsync([
                result.Authorized ? "authorized" : queryOnly || result.Pending ? "pending" : "error",
                result.Number,
                result.VerificationCode,
                xmlPath,
                PgSql.Typed(NpgsqlDbType.Jsonb, msgsArr.ToJsonString()),
                now,
                actorId,
                docId
            ], tok);
            return true;
        }, ct);
    }

    public static async Task<JsonObject> LoadDocumentViewAsync(NpgsqlConnection conn, Guid id, CancellationToken ct)
    {
        var cmd = conn.Sql("""
            select id, company_id, invoice_id, invoice_number, kind, environment, status, series, number,
                   access_key, verification_code, link_url, customer_name, amount, messages::text,
                   issued_at, authorized_at, cancel_reason, cancelled_at, created_at
            from platform_fiscal_document
            where id = $1
            """);
        await using var r = await cmd.ExecuteReaderAsync([id], cancellationToken: ct);
        if (!await r.ReadAsync(ct))
            throw ProblemException.NotFound("Documento fiscal não encontrado.");
        return ReadDocumentView(r);
    }

    public static JsonObject ReadDocumentView(DbDataReader r)
    {
        JsonArray messages;
        try
        {
            messages = r.IsDBNull(14) ? new JsonArray() : (JsonNode.Parse(r.GetString(14)) as JsonArray ?? new JsonArray());
        }
        catch
        {
            messages = new JsonArray();
        }

        var invoiceNumber = r.GetInt64(3);
        return new JsonObject
        {
            ["id"] = r.GetGuid(0).ToString(),
            ["kind"] = r.GetString(4),
            ["environment"] = r.GetString(5),
            ["sourceType"] = "invoice",
            ["sourceId"] = r.GetGuid(2).ToString(),
            ["sourceCode"] = $"Fatura {invoiceNumber}",
            ["status"] = r.GetString(6),
            ["series"] = r.IsDBNull(7) ? null : r.GetString(7),
            ["number"] = r.IsDBNull(8) ? null : r.GetString(8),
            ["accessKey"] = r.IsDBNull(9) ? null : r.GetString(9),
            ["verificationCode"] = r.IsDBNull(10) ? null : r.GetString(10),
            ["linkUrl"] = r.IsDBNull(11) ? null : r.GetString(11),
            ["qrCode"] = null,
            ["consultUrl"] = null,
            ["contingency"] = false,
            ["customerName"] = r.IsDBNull(12) ? null : r.GetString(12),
            ["amount"] = PlatformShared.FormatMoney(r.GetDecimal(13)),
            ["messages"] = messages,
            ["issuedAt"] = r.IsDBNull(15) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(15)),
            ["authorizedAt"] = r.IsDBNull(16) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(16)),
            ["cancelReason"] = r.IsDBNull(17) ? null : r.GetString(17),
            ["cancelledAt"] = r.IsDBNull(18) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(18)),
            ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(19)),
            ["companyId"] = r.GetString(1)
        };
    }
}

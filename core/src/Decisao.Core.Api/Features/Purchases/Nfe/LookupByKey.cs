using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Purchases;

public sealed record NfeKeyRequest(string? Key);

public sealed record NfeKeyLookupResponse(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("accessKey")] string AccessKey,
    [property: JsonPropertyName("valid")] bool Valid,
    [property: JsonPropertyName("ufCode")] string UfCode,
    [property: JsonPropertyName("uf")] string Uf,
    [property: JsonPropertyName("yearMonth")] string YearMonth,
    [property: JsonPropertyName("emitterCnpj")] string EmitterCnpj,
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("series")] string Series,
    [property: JsonPropertyName("number")] string Number,
    [property: JsonPropertyName("emissionType")] string EmissionType,
    [property: JsonPropertyName("alreadyReceived")] bool AlreadyReceived,
    [property: JsonPropertyName("receipt")] NfeExistingReceiptResponse? Receipt,
    [property: JsonPropertyName("supplierPartnerId")] Guid? SupplierPartnerId,
    [property: JsonPropertyName("supplierName")] string? SupplierName,
    [property: JsonPropertyName("fiscalWorkerAvailable")] bool FiscalWorkerAvailable,
    [property: JsonPropertyName("xmlAvailable")] bool XmlAvailable,
    [property: JsonPropertyName("message")] string Message);

public static partial class PurchasesParityEndpoints
{
    [GeneratedRegex("^[0-9]{44}$")]
    private static partial Regex Key44Regex();

    private static async Task<IResult> NfeByKeyAsync(
        HttpContext ctx,
        NfeKeyRequest req,
        DbSession db,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_receipts.create", ct);
        var key = DocumentValidator.DigitsOnly(req.Key ?? string.Empty);
        if (!IsValidAccessKey(key))
            throw ProblemException.Invalid("key", "Chave de acesso inválida: são 44 dígitos com dígito verificador válido.");

        var ufCode = key[..2];
        var yyMM = key[2..6];
        var emitterCnpj = key[6..20];
        var model = key[20..22];
        var series = int.Parse(key[22..25], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        var number = long.Parse(key[25..34], CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
        var emissionType = key[34..35];

        var lookup = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var existingReceipt = await FindReceiptAsync(conn, null, caller.CompanyId, key, token);

            string? storedXmlPath = null;
            {
                var cmd = conn.Sql("""
                    select xml_path
                    from fiscal_document
                    where tenant_id = $1 and company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and access_key = $3 and xml_path is not null
                    order by created_at desc limit 1
                    """);
                storedXmlPath = await cmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, key], token) as string;
            }

            Guid? supplierId = null;
            string? supplierName = null;
            {
                var cmd = conn.Sql("select id, name from active_partner where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and document = $3 limit 1");
                await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, emitterCnpj], cancellationToken: token);
                if (await r.ReadAsync(token))
                {
                    supplierId = r.GetGuid(0);
                    supplierName = r.GetString(1);
                }
            }

            return (existingReceipt, storedXmlPath, supplierId, supplierName);
        }, ct);

        // If the XML already exists in tenant storage (e.g. stored fiscal_document), return full parsed preview
        if (!string.IsNullOrWhiteSpace(lookup.storedXmlPath))
        {
            var xmlBytes = await storage.ReadAsync(lookup.storedXmlPath, ct);
            if (xmlBytes is { Length: > 0 })
            {
                var xmlText = Encoding.UTF8.GetString(xmlBytes);
                var parsed = ParseNfeDocument(xmlText);
                var preview = await db.ReadInScopeAsync(caller, (conn, token) =>
                    BuildNfePreviewAsync(conn, caller.CompanyId, xmlText, parsed, token), ct);
                return Results.Ok(preview);
            }
        }

        var workerOnline = await worker.PingAsync(ct);
        var message = lookup.existingReceipt is not null
            ? $"Chave válida. Esta NF-e já foi vinculada ao recebimento {lookup.existingReceipt.Code}."
            : workerOnline
                ? "Chave de acesso válida. Envie o XML da NF-e em POST /v1/purchase-receipts/parse-nfe-xml para importar os itens."
                : "Chave de acesso válida (worker fiscal offline). Envie o XML da NF-e em POST /v1/purchase-receipts/parse-nfe-xml para importar.";

        var response = new NfeKeyLookupResponse(
            Key: key,
            AccessKey: key,
            Valid: true,
            UfCode: ufCode,
            Uf: IbgeUfToSigla(ufCode),
            YearMonth: $"20{yyMM[..2]}-{yyMM[2..]}",
            EmitterCnpj: emitterCnpj,
            Model: model,
            Series: series,
            Number: number,
            EmissionType: emissionType,
            AlreadyReceived: lookup.existingReceipt is not null,
            Receipt: lookup.existingReceipt,
            SupplierPartnerId: lookup.supplierId,
            SupplierName: lookup.supplierName,
            FiscalWorkerAvailable: workerOnline,
            XmlAvailable: false,
            Message: message);

        return Results.Ok(response);
    }

    public static bool IsValidAccessKey(string key) =>
        Key44Regex().IsMatch(key) && (key[43] - '0') == LocalNfseService.ComputeAccessKeyMod11(key[..43]);

    private static string IbgeUfToSigla(string code) => code switch
    {
        "11" => "RO", "12" => "AC", "13" => "AM", "14" => "RR", "15" => "PA", "16" => "AP", "17" => "TO",
        "21" => "MA", "22" => "PI", "23" => "CE", "24" => "RN", "25" => "PB", "26" => "PE", "27" => "AL", "28" => "SE", "29" => "BA",
        "31" => "MG", "32" => "ES", "33" => "RJ", "35" => "SP",
        "41" => "PR", "42" => "SC", "43" => "RS",
        "50" => "MS", "51" => "MT", "52" => "GO", "53" => "DF",
        _ => "BR"
    };
}

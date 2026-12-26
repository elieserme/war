using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Purchases;

public sealed record NfeXmlRequest(string? Xml);

public sealed record NfeImportSupplierResponse(
    [property: JsonPropertyName("document")] string Document,
    [property: JsonPropertyName("personType")] string PersonType,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("tradeName")] string? TradeName,
    [property: JsonPropertyName("stateRegistration")] string? StateRegistration,
    [property: JsonPropertyName("city")] string? City,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("partnerId")] Guid? PartnerId,
    [property: JsonPropertyName("partnerName")] string? PartnerName,
    [property: JsonPropertyName("isSupplier")] bool IsSupplier);

public sealed record NfeImportPreviewResponse(
    [property: JsonPropertyName("xml")] string Xml,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("number")] string Number,
    [property: JsonPropertyName("series")] string Series,
    [property: JsonPropertyName("issueDate")] string? IssueDate,
    [property: JsonPropertyName("supplier")] NfeImportSupplierResponse Supplier,
    [property: JsonPropertyName("recipientDocument")] string RecipientDocument,
    [property: JsonPropertyName("forThisCompany")] bool ForThisCompany,
    [property: JsonPropertyName("productsTotal")] string ProductsTotal,
    [property: JsonPropertyName("discountAmount")] string DiscountAmount,
    [property: JsonPropertyName("freightAmount")] string FreightAmount,
    [property: JsonPropertyName("otherCosts")] string OtherCosts,
    [property: JsonPropertyName("total")] string Total,
    [property: JsonPropertyName("items")] NfeImportItemResponse[] Items,
    [property: JsonPropertyName("receipt")] NfeExistingReceiptResponse? Receipt);

public static partial class PurchasesParityEndpoints
{
    private static async Task<IResult> ParseNfeXmlAsync(
        HttpContext ctx,
        NfeXmlRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_receipts.create", ct);
        if (string.IsNullOrWhiteSpace(req.Xml))
            throw ProblemException.Invalid("xml", "Envie o XML da NF-e.");

        var parsed = ParseNfeDocument(req.Xml);
        var preview = await db.ReadInScopeAsync(caller, (conn, token) =>
            BuildNfePreviewAsync(conn, caller.CompanyId, req.Xml, parsed, token), ct);

        return Results.Ok(preview);
    }

    private static async Task<NfeImportPreviewResponse> BuildNfePreviewAsync(
        NpgsqlConnection conn,
        string companyId,
        string rawXml,
        ParsedNfe note,
        CancellationToken ct,
        NpgsqlTransaction? tx = null)
    {
        var (freight, otherCosts) = note.Costs();
        var supplierDoc = note.Emit.Document();
        var recipientDoc = note.Dest.Document();

        Guid? partnerId = null;
        string? partnerName = null;
        var isSupplier = false;
        {
            var cmd = conn.Sql("select id, name, is_supplier from active_partner where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and document = $2 limit 1", tx);
            await using var r = await cmd.ExecuteReaderAsync([companyId, supplierDoc], cancellationToken: ct);
            if (await r.ReadAsync(ct))
            {
                partnerId = r.GetGuid(0);
                partnerName = r.GetString(1);
                isSupplier = r.GetBoolean(2);
            }
        }
        var existingReceipt = await FindReceiptAsync(conn, tx, companyId, note.Key, ct);
        var items = await MatchItemsAsync(conn, tx, companyId, partnerId, note, ct);

        var supplier = new NfeImportSupplierResponse(
            Document: supplierDoc,
            PersonType: supplierDoc.Length == 11 ? "individual" : "company",
            Name: LimitRunes(note.Emit.Name, 255),
            TradeName: Optional(LimitRunes(note.Emit.TradeName, 255)),
            StateRegistration: Optional(LimitRunes(note.Emit.Ie, 30)),
            City: Optional(note.Emit.City),
            State: Optional(note.Emit.State),
            PartnerId: partnerId,
            PartnerName: partnerName,
            IsSupplier: isSupplier);

        return new NfeImportPreviewResponse(
            Xml: rawXml,
            Key: note.Key,
            Number: note.Number.Trim(),
            Series: note.Series.Trim(),
            IssueDate: note.IssueDay(),
            Supplier: supplier,
            RecipientDocument: recipientDoc,
            ForThisCompany: recipientDoc.Length == 0 || SameCompanyRoot(recipientDoc, companyId),
            ProductsTotal: Fixed(ParseAmount(note.ProductsTotal), 2),
            DiscountAmount: Fixed(ParseAmount(note.DiscountTotal), 2),
            FreightAmount: Fixed(freight, 2),
            OtherCosts: Fixed(otherCosts, 2),
            Total: Fixed(ParseAmount(note.Total), 2),
            Items: items,
            Receipt: existingReceipt);
    }
}

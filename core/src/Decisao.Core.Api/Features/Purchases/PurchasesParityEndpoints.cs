using Decisao.Core.Api.Infrastructure.Serialization;
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Features.Stock;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Decisao.Core.Api.Features.Purchases;

public sealed record NfeXmlRequest(string? Xml);

public sealed record NfeKeyRequest(string? Key);

public sealed record NfeNewProductInput(
    string? Sku = null,
    string? Name = null,
    Guid? UnitId = null,
    Guid? CategoryId = null,
    Guid? BrandId = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? SalePrice = null);

public sealed record NfeImportItemInput(
    int Number,
    Guid? ProductId = null,
    NfeNewProductInput? NewProduct = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? Quantity = null,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal? NewSalePrice = null);

public sealed record NfeImportRequest(
    string? Xml,
    Guid? SupplierId = null,
    Guid? WarehouseId = null,
    Guid? PaymentTermId = null,
    Guid? FinancialCategoryId = null,
    bool? GeneratePayable = null,
    string? Notes = null,
    NfeImportItemInput[]? Items = null);

public sealed record NfeMatchedProductResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("sku")] string Sku,
    [property: JsonPropertyName("barcode")] string? Barcode,
    [property: JsonPropertyName("salePrice")] string SalePrice,
    [property: JsonPropertyName("unit")] string Unit);

public sealed record NfeImportItemResponse(
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("barcode")] string? Barcode,
    [property: JsonPropertyName("ean")] string? Ean,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("ncm")] string? Ncm,
    [property: JsonPropertyName("cest")] string? Cest,
    [property: JsonPropertyName("cfop")] string Cfop,
    [property: JsonPropertyName("unit")] string Unit,
    [property: JsonPropertyName("unitId")] Guid? UnitId,
    [property: JsonPropertyName("quantity")] string Quantity,
    [property: JsonPropertyName("unitCost")] string UnitCost,
    [property: JsonPropertyName("discountAmount")] string DiscountAmount,
    [property: JsonPropertyName("total")] string Total,
    [property: JsonPropertyName("product")] NfeMatchedProductResponse? Product,
    [property: JsonPropertyName("match")] string? Match);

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

public sealed record NfeExistingReceiptResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("status")] string Status);

public sealed record NfeImportPreviewResponse(
    [property: JsonPropertyName("xml")] string Xml,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("accessKey")] string AccessKey,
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

/// <summary>
/// Parity endpoints for PurchaseOrders and PurchaseReceipts: PDF purchase order rendering (PDFsharp 6.x),
/// zero-reflection XDocument NF-e XML parser, NF-e draft receipt import, and 44-digit NF-e access key lookup.
/// </summary>
public static partial class PurchasesParityEndpoints
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static readonly HashSet<string> ValidBrazilianStates = new(StringComparer.Ordinal)
    {
        "AC","AL","AP","AM","BA","CE","DF","ES","GO","MA","MT","MS","MG","PA","PB","PR","PE","PI","RJ","RN","RS","RO","RR","SC","SP","SE","TO"
    };

    [GeneratedRegex("^[0-9]{44}$")]
    private static partial Regex Key44Regex();

    [GeneratedRegex("^[0-9]{8}$")]
    private static partial Regex NcmRegex();

    [GeneratedRegex("^[0-9]{7}$")]
    private static partial Regex CestRegex();

    public static void MapPurchasesParityEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/v1/purchase-orders/{id:guid}/print", PrintPurchaseOrderPdfAsync)
            .WithTags("PurchaseOrders")
            .WithSummary("Render purchase order as PDF via PDFsharp 6.x");

        routes.MapPost("/v1/purchase-receipts/parse-nfe-xml", ParseNfeXmlAsync)
            .WithTags("PurchaseReceipts")
            .WithSummary("Parse NF-e XML via System.Xml.Linq.XDocument and match supplier/products");

        routes.MapPost("/v1/purchase-receipts/import-nfe", ImportNfeAsync)
            .WithTags("PurchaseReceipts")
            .WithSummary("Import parsed NF-e XML into a draft purchase receipt");

        routes.MapPost("/v1/purchase-receipts/nfe-by-key", NfeByKeyAsync)
            .WithTags("PurchaseReceipts")
            .WithSummary("Validate 44-digit NF-e access key, check duplicate receipts, and load stored XML if available");
    }

    // ---- 1. GET /v1/purchase-orders/{id}/print

    private static async Task<IResult> PrintPurchaseOrderPdfAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_orders.read", ct);

        var data = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var order = await GenericCrudEngine.FindRecordAsync(conn, null, caller.CompanyId, PurchasesEndpoints.OrderSpec, id, false, token)
                ?? throw ProblemException.NotFound();

            caller.RequireStoreAccess(order.GetGuid("storeId"));

            string companyName = string.Empty;
            string? companyPhone = null, companyEmail = null, companyAddress = null;
            await using (var cmd = new NpgsqlCommand("""
                select coalesce(nullif(trade_name, ''), legal_name), phone, email,
                       street, number, district, city, state, zip_code
                from company where id = $1
                """, conn))
            {
                cmd.Parameters.AddWithValue(caller.CompanyId);
                await using var r = await cmd.ExecuteReaderAsync(token);
                if (await r.ReadAsync(token))
                {
                    companyName = r.GetString(0);
                    companyPhone = r.IsDBNull(1) ? null : r.GetString(1);
                    companyEmail = r.IsDBNull(2) ? null : r.GetString(2);
                    companyAddress = FormatAddress(
                        r.IsDBNull(3) ? null : r.GetString(3),
                        r.IsDBNull(4) ? null : r.GetString(4),
                        r.IsDBNull(5) ? null : r.GetString(5),
                        r.IsDBNull(6) ? null : r.GetString(6),
                        r.IsDBNull(7) ? null : r.GetString(7),
                        r.IsDBNull(8) ? null : r.GetString(8));
                }
            }

            string? storeName = null;
            var storeId = order.GetGuid("storeId");
            if (storeId.HasValue)
            {
                await using var cmd = new NpgsqlCommand("select name from store where tenant_id = $1 and id = $2", conn);
                cmd.Parameters.AddWithValue(caller.CompanyId);
                cmd.Parameters.AddWithValue(storeId.Value);
                storeName = await cmd.ExecuteScalarAsync(token) as string;
            }

            string supplierName = "-", supplierDoc = "-";
            string? supplierPhone = null, supplierEmail = null, supplierAddress = null;
            var supplierId = order.GetGuid("supplierId");
            if (supplierId.HasValue)
            {
                await using (var cmd = new NpgsqlCommand("""
                    select p.name, p.document, coalesce(p.phone, p.mobile), p.email,
                           a.street, a.number, a.district, a.city, a.state, a.zip_code
                    from partner p
                    left join partner_address a on a.tenant_id = p.tenant_id and a.partner_id = p.id
                    where p.tenant_id = $1 and p.id = $2
                    order by a.is_default desc nulls last, a.id
                    limit 1
                    """, conn))
                {
                    cmd.Parameters.AddWithValue(caller.CompanyId);
                    cmd.Parameters.AddWithValue(supplierId.Value);
                    await using var r = await cmd.ExecuteReaderAsync(token);
                    if (await r.ReadAsync(token))
                    {
                        supplierName = r.GetString(0);
                        supplierDoc = r.IsDBNull(1) ? "-" : r.GetString(1);
                        supplierPhone = r.IsDBNull(2) ? null : r.GetString(2);
                        supplierEmail = r.IsDBNull(3) ? null : r.GetString(3);
                        supplierAddress = FormatAddress(
                            r.IsDBNull(4) ? null : r.GetString(4),
                            r.IsDBNull(5) ? null : r.GetString(5),
                            r.IsDBNull(6) ? null : r.GetString(6),
                            r.IsDBNull(7) ? null : r.GetString(7),
                            r.IsDBNull(8) ? null : r.GetString(8),
                            r.IsDBNull(9) ? null : r.GetString(9));
                    }
                }
            }

            string? paymentTermName = null;
            var termId = order.GetGuid("paymentTermId");
            if (termId.HasValue)
            {
                await using var cmd = new NpgsqlCommand("select name from payment_term where tenant_id = $1 and id = $2", conn);
                cmd.Parameters.AddWithValue(caller.CompanyId);
                cmd.Parameters.AddWithValue(termId.Value);
                paymentTermName = await cmd.ExecuteScalarAsync(token) as string;
            }

            var itemSpec = PurchasesEndpoints.OrderSpec.Children[0];
            var pids = order.Children[0].Select(i => (Guid)i.Get(itemSpec, "productId")!).Distinct().ToArray();
            var productMeta = new Dictionary<Guid, (string Sku, string Unit)>(pids.Length);
            if (pids.Length > 0)
            {
                await using var cmd = new NpgsqlCommand("""
                    select p.id, p.sku, coalesce(u.code, 'UN')
                    from product p
                    left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
                    where p.tenant_id = $1 and p.id = any($2)
                    """, conn);
                cmd.Parameters.AddWithValue(caller.CompanyId);
                cmd.Parameters.AddWithValue(pids);
                await using var r = await cmd.ExecuteReaderAsync(token);
                while (await r.ReadAsync(token))
                    productMeta[r.GetGuid(0)] = (r.GetString(1), r.GetString(2));
            }

            return new PurchaseOrderPdfContext(
                Order: order,
                CompanyName: companyName,
                CompanyDoc: caller.CompanyId,
                CompanyPhone: companyPhone,
                CompanyEmail: companyEmail,
                CompanyAddress: companyAddress,
                StoreName: storeName,
                SupplierName: supplierName,
                SupplierDoc: supplierDoc,
                SupplierPhone: supplierPhone,
                SupplierEmail: supplierEmail,
                SupplierAddress: supplierAddress,
                PaymentTermName: paymentTermName,
                ProductMeta: productMeta);
        }, ct);

        var code = data.Order.GetString("code") ?? id.ToString("N");
        var pdfBytes = RenderPurchaseOrderPdf(data);
        return Results.File(pdfBytes, "application/pdf", $"pedido-compra-{code}.pdf");
    }

    private static byte[] RenderPurchaseOrderPdf(PurchaseOrderPdfContext ctx)
    {
        PdfDocumentRenderer.EnsureFontResolver();

        using var document = new PdfDocument();
        var order = ctx.Order;
        var code = order.GetString("code") ?? "-";
        var status = order.GetString("status") ?? "draft";
        var docTitle = $"PEDIDO DE COMPRA {code}";

        document.Info.Title = docTitle;
        document.Info.Creator = "decisao.net Core AOT";

        var titleFont = new XFont("Sans", 14, XFontStyleEx.Bold);
        var sectionFont = new XFont("Sans", 10, XFontStyleEx.Bold);
        var boldFont = new XFont("Sans", 8.5, XFontStyleEx.Bold);
        var bodyFont = new XFont("Sans", 8.5, XFontStyleEx.Regular);
        var smallFont = new XFont("Sans", 7.5, XFontStyleEx.Regular);

        const double margin = 36;
        const double lineH = 14;

        var page = document.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        var gfx = XGraphics.FromPdfPage(page);
        double pageWidth = page.Width.Point;
        double usableW = pageWidth - (margin * 2);
        double y = margin;

        void EnsureSpace(double needed)
        {
            if (y + needed <= page.Height.Point - margin) return;
            gfx.Dispose();
            page = document.AddPage();
            page.Size = PdfSharp.PageSize.A4;
            gfx = XGraphics.FromPdfPage(page);
            y = margin;
        }

        // Header
        gfx.DrawString(ctx.CompanyName, titleFont, XBrushes.Black, new XPoint(margin, y + 12));
        gfx.DrawString(docTitle, titleFont, XBrushes.Black, new XRect(margin, y, usableW, 16), XStringFormats.TopRight);
        y += 18;

        var headerSub = $"CNPJ: {FormatDoc(ctx.CompanyDoc)}" + (ctx.StoreName is not null ? $"  |  Loja: {ctx.StoreName}" : "");
        gfx.DrawString(headerSub, smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
        gfx.DrawString($"Situação: {TranslatePurchaseStatus(status)}", boldFont, XBrushes.Black, new XRect(margin, y, usableW, 12), XStringFormats.TopRight);
        y += 12;

        if (!string.IsNullOrWhiteSpace(ctx.CompanyAddress))
        {
            gfx.DrawString(Truncate(ctx.CompanyAddress, 95), smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 11;
        }
        var compContact = string.Join("  |  ", new[] { ctx.CompanyPhone, ctx.CompanyEmail }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (!string.IsNullOrWhiteSpace(compContact))
        {
            gfx.DrawString(Truncate(compContact, 90), smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 11;
        }

        y += 4;
        gfx.DrawLine(XPens.Black, margin, y, pageWidth - margin, y);
        y += 10;

        // Order dates & term
        var issueDate = order.Get("issueDate") is DateOnly d ? d.ToString("dd/MM/yyyy", PtBr) : "-";
        var expectedDate = order.Get("expectedDate") is DateOnly ed ? ed.ToString("dd/MM/yyyy", PtBr) : "-";
        gfx.DrawString($"Emissão: {issueDate}", bodyFont, XBrushes.Black, new XPoint(margin, y + 10));
        gfx.DrawString($"Previsão de entrega: {expectedDate}", bodyFont, XBrushes.Black, new XPoint(margin + 140, y + 10));
        if (!string.IsNullOrWhiteSpace(ctx.PaymentTermName))
            gfx.DrawString($"Condição: {Truncate(ctx.PaymentTermName, 32)}", bodyFont, XBrushes.Black, new XRect(margin, y, usableW, 12), XStringFormats.TopRight);
        y += 16;

        // Supplier block
        gfx.DrawString("Fornecedor", sectionFont, XBrushes.Black, new XPoint(margin, y + 10));
        y += 14;
        gfx.DrawString(Truncate(ctx.SupplierName, 65), boldFont, XBrushes.Black, new XPoint(margin, y + 10));
        gfx.DrawString($"CPF/CNPJ: {FormatDoc(ctx.SupplierDoc)}", bodyFont, XBrushes.Black, new XRect(margin, y, usableW, 12), XStringFormats.TopRight);
        y += 13;

        if (!string.IsNullOrWhiteSpace(ctx.SupplierAddress))
        {
            gfx.DrawString(Truncate(ctx.SupplierAddress, 95), smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 11;
        }
        var supContact = string.Join("  |  ", new[] { ctx.SupplierPhone, ctx.SupplierEmail }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (!string.IsNullOrWhiteSpace(supContact))
        {
            gfx.DrawString(Truncate(supContact, 90), smallFont, XBrushes.DarkSlateGray, new XPoint(margin, y + 9));
            y += 12;
        }

        y += 6;
        void DrawItemsHeader()
        {
            gfx.DrawRectangle(XBrushes.LightGray, margin, y, usableW, 16);
            gfx.DrawString("#", boldFont, XBrushes.Black, new XPoint(margin + 3, y + 11));
            gfx.DrawString("SKU / Ref.", boldFont, XBrushes.Black, new XPoint(margin + 22, y + 11));
            gfx.DrawString("Descrição", boldFont, XBrushes.Black, new XPoint(margin + 92, y + 11));
            gfx.DrawString("Qtd", boldFont, XBrushes.Black, new XRect(margin + 292, y + 2, 52, 12), XStringFormats.TopRight);
            gfx.DrawString("Custo Unit.", boldFont, XBrushes.Black, new XRect(margin + 348, y + 2, 62, 12), XStringFormats.TopRight);
            gfx.DrawString("Desc.", boldFont, XBrushes.Black, new XRect(margin + 413, y + 2, 48, 12), XStringFormats.TopRight);
            gfx.DrawString("Total", boldFont, XBrushes.Black, new XRect(margin + 464, y + 2, usableW - 467, 12), XStringFormats.TopRight);
            y += 18;
        }

        DrawItemsHeader();

        var itemSpec = PurchasesEndpoints.OrderSpec.Children[0];
        foreach (var item in order.Children[0])
        {
            if (y + lineH > page.Height.Point - margin - 20)
            {
                EnsureSpace(40);
                DrawItemsHeader();
            }

            var line = item.Get(itemSpec, "line")?.ToString() ?? "";
            var pid = (Guid)item.Get(itemSpec, "productId")!;
            var (sku, unit) = ctx.ProductMeta.TryGetValue(pid, out var pm) ? pm : ("-", "UN");
            var supSku = item.Get(itemSpec, "supplierSku") as string;
            var codeCol = Truncate(string.IsNullOrWhiteSpace(supSku) ? sku : supSku, 13);
            var desc = Truncate(item.Get(itemSpec, "description") as string ?? "", 37);
            var qty = (decimal)(item.Get(itemSpec, "quantity") ?? 0m);
            var cost = (decimal)(item.Get(itemSpec, "unitCost") ?? 0m);
            var disc = (decimal)(item.Get(itemSpec, "discountAmount") ?? 0m);
            var lineTot = (decimal)(item.Get(itemSpec, "total") ?? 0m);

            gfx.DrawString(line, bodyFont, XBrushes.Black, new XPoint(margin + 3, y + 10));
            gfx.DrawString(codeCol, smallFont, XBrushes.Black, new XPoint(margin + 22, y + 10));
            gfx.DrawString(desc, bodyFont, XBrushes.Black, new XPoint(margin + 92, y + 10));
            gfx.DrawString($"{qty.ToString("0.####", PtBr)} {unit}", bodyFont, XBrushes.Black, new XRect(margin + 292, y + 1, 52, 12), XStringFormats.TopRight);
            gfx.DrawString(cost.ToString("N4", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 348, y + 1, 62, 12), XStringFormats.TopRight);
            gfx.DrawString(disc.ToString("N2", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 413, y + 1, 48, 12), XStringFormats.TopRight);
            gfx.DrawString(lineTot.ToString("N2", PtBr), bodyFont, XBrushes.Black, new XRect(margin + 464, y + 1, usableW - 467, 12), XStringFormats.TopRight);
            y += lineH;
        }

        // Totals
        EnsureSpace(95);
        y += 4;
        gfx.DrawLine(XPens.Gray, margin, y, pageWidth - margin, y);
        y += 8;

        void DrawTotalRow(string label, decimal amount, bool emphasize = false)
        {
            var f = emphasize ? sectionFont : bodyFont;
            gfx.DrawString(label, f, XBrushes.Black, new XRect(margin + 300, y, 120, 14), XStringFormats.TopRight);
            gfx.DrawString(amount.ToString("C", PtBr), f, XBrushes.Black, new XRect(margin + 425, y, usableW - 428, 14), XStringFormats.TopRight);
            y += emphasize ? 16 : 13;
        }

        DrawTotalRow("Subtotal:", order.GetDecimal("subtotal"));
        var discTotal = order.GetDecimal("discountAmount");
        if (discTotal > 0m) DrawTotalRow("Descontos:", -discTotal);
        var freight = order.GetDecimal("freightAmount");
        if (freight > 0m) DrawTotalRow("Frete:", freight);
        var other = order.GetDecimal("otherCosts");
        if (other > 0m) DrawTotalRow("Outros custos:", other);
        DrawTotalRow("TOTAL:", order.GetDecimal("total"), emphasize: true);

        var notes = order.GetString("notes");
        if (!string.IsNullOrWhiteSpace(notes))
        {
            EnsureSpace(36);
            y += 8;
            gfx.DrawString("Observações:", boldFont, XBrushes.Black, new XPoint(margin, y + 10));
            y += 13;
            foreach (var wrapped in WrapText(notes, 95))
            {
                EnsureSpace(14);
                gfx.DrawString(wrapped, smallFont, XBrushes.Black, new XPoint(margin, y + 9));
                y += 11;
            }
        }

        gfx.Dispose();
        using var ms = new MemoryStream();
        document.Save(ms, false);
        return ms.ToArray();
    }

    // ---- 2. POST /v1/purchase-receipts/parse-nfe-xml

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
        var preview = await db.ReadAsync(caller.CompanyId, (conn, token) =>
            BuildNfePreviewAsync(conn, caller.CompanyId, req.Xml, parsed, token), ct);

        return Results.Ok(preview);
    }

    // ---- 3. POST /v1/purchase-receipts/import-nfe

    private static async Task<IResult> ImportNfeAsync(
        HttpContext ctx,
        NfeImportRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "purchase_receipts.create", ct);
        if (string.IsNullOrWhiteSpace(req.Xml))
            throw ProblemException.Invalid("xml", "Envie o XML da NF-e.");

        var note = ParseNfeDocument(req.Xml);

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);

        // Duplicate NF-e key check
        await using (var dupCmd = tx.CreateCommand(
            "select code from purchase_receipt where tenant_id = $1 and invoice_key = $2 and status <> 'cancelled' limit 1"))
        {
            dupCmd.Parameters.AddWithValue(caller.CompanyId);
            dupCmd.Parameters.AddWithValue(note.Key);
            if (await dupCmd.ExecuteScalarAsync(ct) is string existingCode)
                throw ProblemException.Conflict("nfe_already_received", $"Esta nota já está no recebimento {existingCode}.");
        }

        // Resolve warehouse (required or fallback to tenant's default warehouse)
        var warehouseId = req.WarehouseId;
        if (warehouseId is null)
        {
            await using var whCmd = tx.CreateCommand(
                "select id from warehouse where tenant_id = $1 and is_default order by id limit 1");
            whCmd.Parameters.AddWithValue(caller.CompanyId);
            if (await whCmd.ExecuteScalarAsync(ct) is Guid defWh)
                warehouseId = defWh;
            else
                throw ProblemException.Invalid("warehouseId", "Informe o depósito de destino.");
        }
        await StockService.RequireWarehouseAsync(tx, warehouseId, "warehouseId", ct);

        // Resolve or create supplier
        var supplierId = await ResolveOrCreateSupplierAsync(tx, caller, req.SupplierId, note.Emit, ct);

        // Build units map
        var units = await LoadUnitsAsync(tx.Connection, tx.Transaction, caller.CompanyId, ct);

        // Determine item mappings (either explicit req.Items or auto-match by barcode/SKU/history)
        NfeImportItemInput[] itemInputs;
        if (req.Items is { Length: > 0 })
        {
            itemInputs = req.Items;
        }
        else
        {
            var autoPreview = await BuildNfePreviewAsync(tx.Connection, caller.CompanyId, req.Xml, note, ct, tx.Transaction);
            var autoList = new NfeImportItemInput[autoPreview.Items.Length];
            var unmatched = new ValidationErrors();
            for (var i = 0; i < autoPreview.Items.Length; i++)
            {
                var pit = autoPreview.Items[i];
                if (pit.Product is null)
                    unmatched.Add($"items[{i}].productId", $"Produto não encontrado automaticamente para o item {pit.Number} ({pit.Description}).");
                else
                    autoList[i] = new NfeImportItemInput(pit.Number, ProductId: pit.Product.Id);
            }
            unmatched.ThrowIfAny();
            itemInputs = autoList;
        }

        var given = new Dictionary<int, int>(itemInputs.Length);
        for (var i = 0; i < itemInputs.Length; i++)
        {
            var it = itemInputs[i];
            if (it.Number < 1 || it.Number > note.Det.Count || !given.TryAdd(it.Number, i))
                throw ProblemException.Invalid($"items[{i}].number", "Item da nota inválido ou repetido.");
            if ((it.ProductId is null) == (it.NewProduct is null))
                throw ProblemException.Invalid($"items[{i}].productId", "Escolha o produto do item ou marque para cadastrar.");
        }

        for (var number = 1; number <= note.Det.Count; number++)
        {
            if (!given.ContainsKey(number))
                throw ProblemException.Invalid("items", $"Falta o produto do item {number} da nota.");
        }

        if (itemInputs.Any(i => i.NewProduct is not null))
            caller.Require("products.create");

        var usedSkus = new HashSet<string>(StringComparer.Ordinal);
        var usedBarcodes = new HashSet<string>(StringComparer.Ordinal);

        var receipt = new CrudRecord(PurchasesEndpoints.ReceiptSpec);
        receipt.Set("supplierId", supplierId);
        receipt.Set("warehouseId", warehouseId.Value);
        receipt.Set("invoiceNumber", LimitRunes(note.Number, 20));
        receipt.Set("invoiceSeries", LimitRunes(note.Series, 5));
        receipt.Set("invoiceKey", note.Key);
        if (note.IssueDay() is { } dayStr && DateOnly.TryParseExact(dayStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var invDate))
            receipt.Set("invoiceDate", invDate);
        var (freight, otherCosts) = note.Costs();
        receipt.Set("freightAmount", freight);
        receipt.Set("otherCosts", otherCosts);
        receipt.Set("generatePayable", req.GeneratePayable ?? true);
        receipt.Set("paymentTermId", req.PaymentTermId);
        receipt.Set("financialCategoryId", req.FinancialCategoryId);
        receipt.Set("notes", string.IsNullOrWhiteSpace(req.Notes) ? null : LimitRunes(req.Notes, 5000));

        var receiptItemSpec = PurchasesEndpoints.ReceiptSpec.Children[0];
        for (var number = 1; number <= note.Det.Count; number++)
        {
            var det = note.Det[number - 1];
            var inputIdx = given[number];
            var input = itemInputs[inputIdx];
            var fieldPrefix = $"items[{inputIdx}]";

            var qty = ParseAmount(det.Quantity);
            if (input.Quantity.HasValue)
            {
                if (input.Quantity.Value <= 0m)
                    throw ProblemException.Invalid(fieldPrefix + ".quantity", "Quantidade inválida.");
                qty = input.Quantity.Value;
            }
            qty = Round(qty, 4);
            if (qty < 0.0001m)
                throw ProblemException.Invalid(fieldPrefix + ".quantity", "Quantidade inválida.");

            var detValue = ParseAmount(det.Value);
            var unitCost = ComputeUnitCost(detValue, qty);
            var productId = input.ProductId
                ?? await CreateProductFromNfeAsync(tx, caller, det, input.NewProduct!, unitCost, units, usedSkus, usedBarcodes, fieldPrefix + ".newProduct", ct);

            var lotsJson = await BuildLotsJsonIfTrackedAsync(tx, det, productId, qty, ct);

            var row = new ChildRow(receiptItemSpec.Fields.Count);
            row.Set(receiptItemSpec, "productId", productId);
            row.Set(receiptItemSpec, "description", LimitRunes(det.Description, 255));
            row.Set(receiptItemSpec, "quantity", qty);
            row.Set(receiptItemSpec, "unitCost", unitCost);
            row.Set(receiptItemSpec, "discountAmount", Round(ParseAmount(det.Discount), 2));
            row.Set(receiptItemSpec, "updateSalePrice", input.NewSalePrice.HasValue);
            row.Set(receiptItemSpec, "newSalePrice", input.NewSalePrice.HasValue ? FinanceLedgerService.Scale2(input.NewSalePrice.Value) : null);
            row.Set(receiptItemSpec, "lots", lotsJson);
            receipt.Children[0].Add(row);
        }

        await PurchasesEndpoints.ReceiptSpec.Hooks.ValidateAsync(tx, caller, receipt, null, ct);
        await GenericCrudEngine.InsertRecordAsync(tx, receipt, ct);
        await tx.CommitAsync(ct);

        var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}/v1/purchase-receipts/{receipt.Id!.Value}";
        ctx.Response.Headers.Location = location;
        return GenericCrudEngine.WriteRecordResult(caller, receipt, ctx.RequestServices, StatusCodes.Status201Created);
    }

    // ---- 4. POST /v1/purchase-receipts/nfe-by-key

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
            NfeExistingReceiptResponse? existingReceipt = null;
            await using (var cmd = new NpgsqlCommand("""
                select id, code, status
                from purchase_receipt
                where tenant_id = $1 and invoice_key = $2 and status <> 'cancelled'
                order by created_at desc limit 1
                """, conn))
            {
                cmd.Parameters.AddWithValue(caller.CompanyId);
                cmd.Parameters.AddWithValue(key);
                await using var r = await cmd.ExecuteReaderAsync(token);
                if (await r.ReadAsync(token))
                    existingReceipt = new NfeExistingReceiptResponse(r.GetGuid(0), r.GetString(1), r.GetString(2));
            }

            string? storedXmlPath = null;
            await using (var cmd = new NpgsqlCommand("""
                select xml_path
                from fiscal_document
                where tenant_id = $1 and access_key = $2 and xml_path is not null
                order by created_at desc limit 1
                """, conn))
            {
                cmd.Parameters.AddWithValue(caller.CompanyId);
                cmd.Parameters.AddWithValue(key);
                storedXmlPath = await cmd.ExecuteScalarAsync(token) as string;
            }

            Guid? supplierId = null;
            string? supplierName = null;
            await using (var cmd = new NpgsqlCommand(
                "select id, name from partner where tenant_id = $1 and document = $2 limit 1", conn))
            {
                cmd.Parameters.AddWithValue(caller.CompanyId);
                cmd.Parameters.AddWithValue(emitterCnpj);
                await using var r = await cmd.ExecuteReaderAsync(token);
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
                var preview = await db.ReadAsync(caller.CompanyId, (conn, token) =>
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

    // ---- NF-e XDocument parser (zero reflection, Native AOT safe)

    private static ParsedNfe ParseNfeDocument(string xml)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = 10_000_000
        };

        XDocument doc;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF').Trim()), settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            throw ProblemException.Invalid("xml", "O arquivo não é um XML válido.");
        }

        var infNodes = doc.Descendants().Where(e => e.Name.LocalName == "infNFe").ToList();
        if (infNodes.Count == 0)
            throw ProblemException.Invalid("xml", "O XML não é de uma NF-e.");
        if (infNodes.Count > 1)
            throw ProblemException.Invalid("xml", "O XML tem mais de uma NF-e.");

        var inf = infNodes[0];
        var prot = doc.Descendants().LastOrDefault(e => e.Name.LocalName == "infProt");

        var rawId = (inf.Attributes().LastOrDefault(a => a.Name.LocalName == "Id")?.Value ?? string.Empty).Trim();
        var key = rawId.StartsWith("NFe", StringComparison.Ordinal) ? rawId[3..] : rawId;
        if (!IsValidAccessKey(key))
            throw ProblemException.Invalid("xml", "A chave de acesso da NF-e é inválida.");

        var protStatus = prot is null ? null : ElemText(prot, "cStat").Trim();
        if (!string.IsNullOrEmpty(protStatus) && protStatus is not ("100" or "150"))
            throw ProblemException.Invalid("xml", $"A NF-e não está autorizada (situação {protStatus} na SEFAZ).");

        var emit = ReadParty(Child(inf, "emit"), "enderEmit");
        var dest = ReadParty(Child(inf, "dest"), "enderDest");
        if (emit.Document().Length == 0)
            throw ProblemException.Invalid("xml", "A NF-e não tem o documento do emitente.");

        var dets = new List<ParsedNfeDet>();
        foreach (var detEl in inf.Elements().Where(e => e.Name.LocalName == "det"))
        {
            var prod = Child(detEl, "prod");
            var lots = prod?.Elements()
                .Where(x => x.Name.LocalName == "rastro")
                .Select(r => new ParsedNfeLot(
                    ElemText(r, "nLote"),
                    ElemText(r, "qLote"),
                    ElemText(r, "dFab"),
                    ElemText(r, "dVal")))
                .ToList() ?? [];

            dets.Add(new ParsedNfeDet(
                Number: detEl.Attributes().LastOrDefault(a => a.Name.LocalName == "nItem")?.Value ?? string.Empty,
                Code: ElemText(prod, "cProd"),
                Ean: ElemText(prod, "cEAN"),
                EanTrib: ElemText(prod, "cEANTrib"),
                Description: ElemText(prod, "xProd"),
                Ncm: ElemText(prod, "NCM"),
                Cest: ElemText(prod, "CEST"),
                Cfop: ElemText(prod, "CFOP"),
                Unit: ElemText(prod, "uCom"),
                Quantity: ElemText(prod, "qCom"),
                Value: ElemText(prod, "vProd"),
                Discount: ElemText(prod, "vDesc"),
                Lots: lots));
        }

        if (dets.Count == 0)
            throw ProblemException.Invalid("xml", "A NF-e não tem itens.");
        if (dets.Count > 500)
            throw ProblemException.Invalid("xml", "A NF-e tem mais de 500 itens.");

        return new ParsedNfe(
            Key: key,
            Number: ElemText(inf, "ide", "nNF"),
            Series: ElemText(inf, "ide", "serie"),
            IssuedAt: ElemText(inf, "ide", "dhEmi"),
            IssueDate: ElemText(inf, "ide", "dEmi"),
            ProductsTotal: ElemText(inf, "total", "ICMSTot", "vProd"),
            Freight: ElemText(inf, "total", "ICMSTot", "vFrete"),
            DiscountTotal: ElemText(inf, "total", "ICMSTot", "vDesc"),
            Total: ElemText(inf, "total", "ICMSTot", "vNF"),
            Emit: emit,
            Dest: dest,
            Det: dets);
    }

    private static XElement? Child(XElement? e, string localName) =>
        e?.Elements().LastOrDefault(x => x.Name.LocalName == localName);

    private static string ElemText(XElement? e, params string[] path)
    {
        foreach (var seg in path)
            e = Child(e, seg);
        return e is null ? string.Empty : string.Concat(e.Nodes().OfType<XText>().Select(t => t.Value));
    }

    private static ParsedNfeParty ReadParty(XElement? e, string addrElem) => new(
        Cnpj: ElemText(e, "CNPJ"),
        Cpf: ElemText(e, "CPF"),
        Name: ElemText(e, "xNome"),
        TradeName: ElemText(e, "xFant"),
        Ie: ElemText(e, "IE"),
        Street: ElemText(e, addrElem, "xLgr"),
        Number: ElemText(e, addrElem, "nro"),
        Complement: ElemText(e, addrElem, "xCpl"),
        District: ElemText(e, addrElem, "xBairro"),
        CityCode: ElemText(e, addrElem, "cMun"),
        City: ElemText(e, addrElem, "xMun"),
        State: ElemText(e, addrElem, "UF"),
        ZipCode: ElemText(e, addrElem, "CEP"),
        Phone: ElemText(e, addrElem, "fone"));

    private static async Task<NfeImportPreviewResponse> BuildNfePreviewAsync(
        NpgsqlConnection conn,
        string tenantId,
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
        await using (var cmd = new NpgsqlCommand(
            "select id, name, is_supplier from partner where tenant_id = $1 and document = $2 limit 1", conn, tx))
        {
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(supplierDoc);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                partnerId = r.GetGuid(0);
                partnerName = r.GetString(1);
                isSupplier = r.GetBoolean(2);
            }
        }

        NfeExistingReceiptResponse? existingReceipt = null;
        await using (var cmd = new NpgsqlCommand("""
            select id, code, status
            from purchase_receipt
            where tenant_id = $1 and invoice_key = $2 and status <> 'cancelled'
            order by created_at desc limit 1
            """, conn, tx))
        {
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(note.Key);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
                existingReceipt = new NfeExistingReceiptResponse(r.GetGuid(0), r.GetString(1), r.GetString(2));
        }

        var units = await LoadUnitsAsync(conn, tx, tenantId, ct);

        var barcodes = note.Det.Select(d => d.ValidGtin()).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        var skusUpper = note.Det.Select(d => d.Code.Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var descriptionsLower = note.Det.Select(d => d.Description.Trim().ToLower(CultureInfo.InvariantCulture)).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var rawCodes = note.Det.Select(d => d.Code.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

        var products = new Dictionary<Guid, NfeMatchedProductResponse>();
        var byBarcode = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var bySku = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var byDescription = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var bySupplierCode = new Dictionary<string, Guid>(StringComparer.Ordinal);

        if (barcodes.Length > 0)
        {
            await using var cmd = new NpgsqlCommand("""
                select p.id, p.name, p.sku, p.barcode, p.sale_price, coalesce(u.code, 'UN')
                from product p
                left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
                where p.tenant_id = $1 and p.active and p.barcode = any($2)
                """, conn, tx);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(barcodes);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var p = ReadMatchedProduct(r);
                products[p.Id] = p;
                if (p.Barcode is not null) byBarcode.TryAdd(p.Barcode, p.Id);
            }
        }

        if (skusUpper.Length > 0)
        {
            await using var cmd = new NpgsqlCommand("""
                select p.id, p.name, p.sku, p.barcode, p.sale_price, coalesce(u.code, 'UN')
                from product p
                left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
                where p.tenant_id = $1 and p.active and upper(p.sku) = any($2)
                """, conn, tx);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(skusUpper);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var p = ReadMatchedProduct(r);
                products.TryAdd(p.Id, p);
                bySku.TryAdd(p.Sku.ToUpperInvariant(), p.Id);
            }
        }

        if (partnerId.HasValue && descriptionsLower.Length > 0)
        {
            await using var cmd = new NpgsqlCommand("""
                select p.id, p.name, p.sku, p.barcode, p.sale_price, coalesce(u.code, 'UN'), lower(ri.description)
                from product p
                left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
                join purchase_receipt_item ri on ri.tenant_id = p.tenant_id and ri.product_id = p.id
                join purchase_receipt r on r.tenant_id = ri.tenant_id and r.id = ri.receipt_id
                where p.tenant_id = $1 and p.active and r.supplier_id = $2 and r.status <> 'cancelled'
                  and lower(ri.description) = any($3)
                order by r.created_at desc
                """, conn, tx);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(partnerId.Value);
            cmd.Parameters.AddWithValue(descriptionsLower);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var p = ReadMatchedProduct(r);
                products.TryAdd(p.Id, p);
                if (!r.IsDBNull(6)) byDescription.TryAdd(r.GetString(6), p.Id);
            }
        }

        if (partnerId.HasValue && rawCodes.Length > 0)
        {
            await using var cmd = new NpgsqlCommand("""
                select p.id, p.name, p.sku, p.barcode, p.sale_price, coalesce(u.code, 'UN'), oi.supplier_sku
                from product p
                left join unit u on u.tenant_id = p.tenant_id and u.id = p.unit_id
                join purchase_order_item oi on oi.tenant_id = p.tenant_id and oi.product_id = p.id
                join purchase_order o on o.tenant_id = oi.tenant_id and o.id = oi.purchase_order_id
                where p.tenant_id = $1 and p.active and o.supplier_id = $2 and oi.supplier_sku = any($3)
                order by o.created_at desc
                """, conn, tx);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(partnerId.Value);
            cmd.Parameters.AddWithValue(rawCodes);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var p = ReadMatchedProduct(r);
                products.TryAdd(p.Id, p);
                if (!r.IsDBNull(6)) bySupplierCode.TryAdd(r.GetString(6), p.Id);
            }
        }

        var items = new NfeImportItemResponse[note.Det.Count];
        for (var i = 0; i < note.Det.Count; i++)
        {
            var d = note.Det[i];
            var qty = ParseAmount(d.Quantity);
            var val = ParseAmount(d.Value);
            var unit = d.Unit.Trim().ToUpperInvariant();
            var barcode = d.ValidGtin();
            var code = d.Code.Trim();
            var descLower = d.Description.Trim().ToLower(CultureInfo.InvariantCulture);

            NfeMatchedProductResponse? matched = null;
            string? matchSource = null;
            if (barcode is not null && byBarcode.TryGetValue(barcode, out var byBarId))
            {
                matched = products[byBarId];
                matchSource = "barcode";
            }
            else if (code.Length > 0 && bySku.TryGetValue(code.ToUpperInvariant(), out var bySkuId))
            {
                matched = products[bySkuId];
                matchSource = "sku";
            }
            else if (byDescription.TryGetValue(descLower, out var byDescId))
            {
                matched = products[byDescId];
                matchSource = "history";
            }
            else if (code.Length > 0 && bySupplierCode.TryGetValue(code, out var bySupId))
            {
                matched = products[bySupId];
                matchSource = "supplier_code";
            }

            var itemNumber = int.TryParse(d.Number.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedNum)
                ? parsedNum
                : i + 1;

            items[i] = new NfeImportItemResponse(
                Number: itemNumber,
                Code: code,
                Barcode: barcode,
                Ean: Optional(d.Ean),
                Description: LimitRunes(d.Description, 255),
                Ncm: ValidNcm(d.Ncm),
                Cest: ValidCest(d.Cest),
                Cfop: d.Cfop.Trim(),
                Unit: unit,
                UnitId: units.TryGetValue(unit, out var uid) ? uid : null,
                Quantity: Fixed(qty, 4),
                UnitCost: Fixed(ComputeUnitCost(val, qty), 4),
                DiscountAmount: Fixed(ParseAmount(d.Discount), 2),
                Total: Fixed(val, 2),
                Product: matched,
                Match: matchSource);
        }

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
            AccessKey: note.Key,
            Number: note.Number.Trim(),
            Series: note.Series.Trim(),
            IssueDate: note.IssueDay(),
            Supplier: supplier,
            RecipientDocument: recipientDoc,
            ForThisCompany: recipientDoc.Length == 0 || SameCompanyRoot(recipientDoc, tenantId),
            ProductsTotal: Fixed(ParseAmount(note.ProductsTotal), 2),
            DiscountAmount: Fixed(ParseAmount(note.DiscountTotal), 2),
            FreightAmount: Fixed(freight, 2),
            OtherCosts: Fixed(otherCosts, 2),
            Total: Fixed(ParseAmount(note.Total), 2),
            Items: items,
            Receipt: existingReceipt);
    }

    private static async Task<Guid> ResolveOrCreateSupplierAsync(
        DbWriteTx tx,
        CallerContext caller,
        Guid? givenSupplierId,
        ParsedNfeParty emit,
        CancellationToken ct)
    {
        if (givenSupplierId.HasValue)
            return givenSupplierId.Value;

        var document = emit.Document();
        await using (var lockCmd = tx.CreateCommand(
            "select id from partner where tenant_id = $1 and document = $2 for update"))
        {
            lockCmd.Parameters.AddWithValue(caller.CompanyId);
            lockCmd.Parameters.AddWithValue(document);
            if (await lockCmd.ExecuteScalarAsync(ct) is Guid existingId)
            {
                var existing = await GenericCrudEngine.FindRecordAsync(
                    tx.Connection, tx.Transaction, caller.CompanyId, PartnersEndpoints.PartnerSpec, existingId, true, ct)!;
                if (existing is not null)
                {
                    if (existing.GetBool("isSupplier") && existing.GetBool("active"))
                        return existingId;

                    caller.Require("partners.update");
                    var updated = existing.Clone();
                    updated.Set("isSupplier", true);
                    updated.Set("active", true);
                    await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
                    return existingId;
                }
            }
        }

        caller.Require("partners.create");
        var partner = new CrudRecord(PartnersEndpoints.PartnerSpec);
        partner.Set("personType", document.Length == 11 ? "individual" : "company");
        partner.Set("document", document);
        partner.Set("name", LimitRunes(emit.Name, 255));
        partner.Set("tradeName", Optional(LimitRunes(emit.TradeName, 255)));
        partner.Set("stateRegistration", Optional(LimitRunes(emit.Ie, 30)));
        partner.Set("ieIndicator", string.IsNullOrWhiteSpace(emit.Ie) ? "non_contributor" : "contributor");
        var phone = DocumentValidator.DigitsOnly(emit.Phone);
        partner.Set("phone", phone.Length > 0 ? LimitRunes(phone, 20) : null);
        partner.Set("isCustomer", false);
        partner.Set("isSupplier", true);
        partner.Set("creditLimit", 0m);
        partner.Set("tags", Array.Empty<string>());
        partner.Set("active", true);

        var state = emit.State.Trim().ToUpperInvariant();
        if (emit.Street.Trim().Length > 0 && emit.City.Trim().Length > 0 && ValidBrazilianStates.Contains(state))
        {
            var addrSpec = PartnersEndpoints.PartnerSpec.Children[0];
            var addr = new ChildRow(addrSpec.Fields.Count);
            var zip = DocumentValidator.DigitsOnly(emit.ZipCode);
            var ibge = DocumentValidator.DigitsOnly(emit.CityCode);
            addr.Set(addrSpec, "kind", "main");
            addr.Set(addrSpec, "zipCode", zip.Length == 8 ? zip : null);
            addr.Set(addrSpec, "street", LimitRunes(emit.Street, 255));
            addr.Set(addrSpec, "number", Optional(LimitRunes(emit.Number, 20)));
            addr.Set(addrSpec, "complement", Optional(LimitRunes(emit.Complement, 255)));
            addr.Set(addrSpec, "district", Optional(LimitRunes(emit.District, 255)));
            addr.Set(addrSpec, "city", LimitRunes(emit.City, 255));
            addr.Set(addrSpec, "cityIbgeCode", ibge.Length == 7 ? ibge : null);
            addr.Set(addrSpec, "state", state);
            addr.Set(addrSpec, "country", "BR");
            addr.Set(addrSpec, "isDefault", true);
            partner.Children[0].Add(addr);
        }

        await PartnersEndpoints.PartnerSpec.Hooks.ValidateAsync(tx, caller, partner, null, ct);
        await GenericCrudEngine.InsertRecordAsync(tx, partner, ct);
        return partner.Id!.Value;
    }

    private static async Task<Guid> CreateProductFromNfeAsync(
        DbWriteTx tx,
        CallerContext caller,
        ParsedNfeDet det,
        NfeNewProductInput given,
        decimal cost,
        Dictionary<string, Guid> units,
        HashSet<string> usedSkus,
        HashSet<string> usedBarcodes,
        string prefix,
        CancellationToken ct)
    {
        var sku = await AllocateFreeSkuAsync(tx, given.Sku, det.Code, usedSkus, prefix + ".sku", ct);
        var name = !string.IsNullOrWhiteSpace(given.Name) ? LimitRunes(given.Name, 255) : LimitRunes(det.Description, 255);
        var unitCode = det.Unit.Trim().ToUpperInvariant();
        var unitId = given.UnitId
            ?? (units.TryGetValue(unitCode, out var byCode) ? byCode
                : units.TryGetValue("UN", out var un) ? un : (Guid?)null)
            ?? throw ProblemException.Invalid(prefix + ".unitId", "Escolha a unidade do produto.");

        string? barcode = null;
        if (det.ValidGtin() is { } gtin && !usedBarcodes.Contains(gtin))
        {
            await using var bCmd = tx.CreateCommand("select exists (select 1 from product where tenant_id = $1 and barcode = $2)");
            bCmd.Parameters.AddWithValue(tx.TenantId);
            bCmd.Parameters.AddWithValue(gtin);
            if (!(bool)(await bCmd.ExecuteScalarAsync(ct))!)
            {
                barcode = gtin;
                usedBarcodes.Add(gtin);
            }
        }

        var prod = new CrudRecord(ProductsEndpoints.ProductSpec);
        prod.Set("kind", "product");
        prod.Set("sku", sku);
        prod.Set("barcode", barcode);
        prod.Set("name", name);
        prod.Set("categoryId", given.CategoryId);
        prod.Set("brandId", given.BrandId);
        prod.Set("unitId", unitId);
        prod.Set("costPrice", Round(cost, 4));
        prod.Set("averageCost", 0m);
        prod.Set("salePrice", FinanceLedgerService.Scale2(given.SalePrice ?? 0m));
        prod.Set("controlsStock", true);
        prod.Set("minStock", 0m);
        prod.Set("ncm", ValidNcm(det.Ncm));
        prod.Set("cest", ValidCest(det.Cest));
        prod.Set("origin", (short)0);
        prod.Set("allowFraction", false);
        prod.Set("tracking", "none");
        prod.Set("tags", Array.Empty<string>());
        prod.Set("active", true);

        await ProductsEndpoints.ProductSpec.Hooks.ValidateAsync(tx, caller, prod, null, ct);
        await GenericCrudEngine.InsertRecordAsync(tx, prod, ct);
        return prod.Id!.Value;
    }

    private static async Task<string> AllocateFreeSkuAsync(
        DbWriteTx tx,
        string? givenSku,
        string fallbackCode,
        HashSet<string> usedSkus,
        string field,
        CancellationToken ct)
    {
        async Task<bool> TakenAsync(string candidate)
        {
            if (usedSkus.Contains(candidate)) return true;
            await using var cmd = tx.CreateCommand("select exists (select 1 from product where tenant_id = $1 and sku = $2)");
            cmd.Parameters.AddWithValue(tx.TenantId);
            cmd.Parameters.AddWithValue(candidate);
            return (bool)(await cmd.ExecuteScalarAsync(ct))!;
        }

        if (!string.IsNullOrWhiteSpace(givenSku))
        {
            var sku = LimitRunes(givenSku, 60).ToUpperInvariant();
            if (await TakenAsync(sku))
                throw ProblemException.Invalid(field, "Já existe um produto com este SKU.");
            usedSkus.Add(sku);
            return sku;
        }

        var stem = LimitRunes(fallbackCode, 55).ToUpperInvariant();
        if (stem.Length == 0) stem = "NF";
        for (var i = 1; i < 1000; i++)
        {
            var candidate = i == 1 ? stem : $"{stem}-{i}";
            if (!await TakenAsync(candidate))
            {
                usedSkus.Add(candidate);
                return candidate;
            }
        }
        throw ProblemException.Invalid(field, "Informe o SKU do produto.");
    }

    private static async Task<string> BuildLotsJsonIfTrackedAsync(
        DbWriteTx tx,
        ParsedNfeDet det,
        Guid productId,
        decimal expectedQty,
        CancellationToken ct)
    {
        if (det.Lots.Count == 0) return "[]";

        await using var cmd = tx.CreateCommand("select tracking from product where tenant_id = $1 and id = $2");
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(productId);
        if (await cmd.ExecuteScalarAsync(ct) as string != "lot") return "[]";

        var parsed = new List<(string Code, decimal Qty, string? Mfg, string? Exp)>(det.Lots.Count);
        var sum = 0m;
        foreach (var l in det.Lots)
        {
            var q = Round(ParseAmount(l.Quantity), 4);
            var code = LimitRunes(l.Number, 60);
            if (code.Length == 0 || q <= 0m) return "[]";
            sum += q;
            parsed.Add((code, q, ExtractDate(l.Manufacturing), ExtractDate(l.Expiration)));
        }

        if (Round(sum, 4) != Round(expectedQty, 4)) return "[]";

        var buf = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buf))
        {
            w.WriteStartArray();
            foreach (var (code, q, mfg, exp) in parsed)
            {
                w.WriteStartObject();
                w.WriteString("code", code);
                w.WriteString("quantity", DecimalText.Plain(q));
                if (mfg is not null) w.WriteString("manufacturingDate", mfg);
                if (exp is not null) w.WriteString("expirationDate", exp);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buf.WrittenSpan);
    }

    private static async Task<Dictionary<string, Guid>> LoadUnitsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        string tenantId,
        CancellationToken ct)
    {
        var units = new Dictionary<string, Guid>(StringComparer.Ordinal);
        await using var cmd = new NpgsqlCommand("select id, code from unit where tenant_id = $1", conn, tx);
        cmd.Parameters.AddWithValue(tenantId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            units[r.GetString(1).Trim().ToUpperInvariant()] = r.GetGuid(0);
        return units;
    }

    private static NfeMatchedProductResponse ReadMatchedProduct(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0),
        Name: r.GetString(1),
        Sku: r.GetString(2),
        Barcode: r.IsDBNull(3) ? null : r.GetString(3),
        SalePrice: Fixed(r.GetDecimal(4), 2),
        Unit: r.GetString(5));

    public static bool IsValidAccessKey(string key) =>
        Key44Regex().IsMatch(key) && (key[43] - '0') == LocalNfseService.ComputeAccessKeyMod11(key[..43]);

    private static bool SameCompanyRoot(string a, string b) =>
        a.Length == 14 && b.Length == 14 ? a[..8] == b[..8] : string.Equals(a, b, StringComparison.Ordinal);

    private static decimal ParseAmount(string text) =>
        decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture, out var d) ? d : 0m;

    private static decimal Round(decimal d, int places) => Math.Round(d, places, MidpointRounding.AwayFromZero);

    private static string Fixed(decimal d, int places) => Round(d, places).ToString("F" + places, CultureInfo.InvariantCulture);

    private static decimal ComputeUnitCost(decimal value, decimal qty) => qty > 0m ? Round(value / qty, 4) : 0m;

    private static string? Optional(string text) => text.Trim() is { Length: > 0 } t ? t : null;

    private static string? ValidNcm(string text) => NcmRegex().IsMatch(text.Trim()) ? text.Trim() : null;

    private static string? ValidCest(string text) => CestRegex().IsMatch(text.Trim()) ? text.Trim() : null;

    private static string? ExtractDate(string text)
    {
        var t = text.Trim();
        return t.Length >= 10 && DateOnly.TryParseExact(t[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? t[..10]
            : null;
    }

    private static string LimitRunes(string text, int max)
    {
        var t = text.Trim();
        if (t.Length <= max) return t;
        var sb = new StringBuilder(max);
        var count = 0;
        foreach (var rune in t.EnumerateRunes())
        {
            if (count++ >= max) break;
            sb.Append(rune);
        }
        return sb.ToString();
    }

    private static string IbgeUfToSigla(string code) => code switch
    {
        "11" => "RO", "12" => "AC", "13" => "AM", "14" => "RR", "15" => "PA", "16" => "AP", "17" => "TO",
        "21" => "MA", "22" => "PI", "23" => "CE", "24" => "RN", "25" => "PB", "26" => "PE", "27" => "AL", "28" => "SE", "29" => "BA",
        "31" => "MG", "32" => "ES", "33" => "RJ", "35" => "SP",
        "41" => "PR", "42" => "SC", "43" => "RS",
        "50" => "MS", "51" => "MT", "52" => "GO", "53" => "DF",
        _ => "BR"
    };

    private static string TranslatePurchaseStatus(string status) => status switch
    {
        "draft" => "Rascunho",
        "sent" => "Enviado",
        "partially_received" => "Recebido parcialmente",
        "received" => "Recebido",
        "cancelled" => "Cancelado",
        _ => status
    };

    private static string FormatDoc(string? doc)
    {
        if (string.IsNullOrWhiteSpace(doc)) return "-";
        var d = doc.Trim();
        if (d.Length == 14) return $"{d[..2]}.{d[2..5]}.{d[5..8]}/{d[8..12]}-{d[12..]}";
        if (d.Length == 11) return $"{d[..3]}.{d[3..6]}.{d[6..9]}-{d[9..]}";
        return d;
    }

    private static string? FormatAddress(string? street, string? number, string? district, string? city, string? state, string? zip)
    {
        var parts = new List<string>(5);
        if (!string.IsNullOrWhiteSpace(street))
            parts.Add(string.IsNullOrWhiteSpace(number) ? street.Trim() : $"{street.Trim()}, {number.Trim()}");
        if (!string.IsNullOrWhiteSpace(district)) parts.Add(district.Trim());
        if (!string.IsNullOrWhiteSpace(city))
            parts.Add(string.IsNullOrWhiteSpace(state) ? city.Trim() : $"{city.Trim()}/{state.Trim()}");
        if (!string.IsNullOrWhiteSpace(zip)) parts.Add($"CEP {zip.Trim()}");
        return parts.Count > 0 ? string.Join(" - ", parts) : null;
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";

    private static IEnumerable<string> WrapText(string text, int maxChars)
    {
        foreach (var paragraph in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (paragraph.Length <= maxChars)
            {
                yield return paragraph;
                continue;
            }
            var line = string.Empty;
            foreach (var word in paragraph.Split(' '))
            {
                if (line.Length == 0) line = word;
                else if (line.Length + 1 + word.Length <= maxChars) line += " " + word;
                else { yield return line; line = word; }
            }
            if (line.Length > 0) yield return line;
        }
    }

    private sealed record ParsedNfeLot(string Number, string Quantity, string Manufacturing, string Expiration);

    private sealed record ParsedNfeDet(
        string Number,
        string Code,
        string Ean,
        string EanTrib,
        string Description,
        string Ncm,
        string Cest,
        string Cfop,
        string Unit,
        string Quantity,
        string Value,
        string Discount,
        List<ParsedNfeLot> Lots)
    {
        public string? ValidGtin()
        {
            var e1 = Ean.Trim();
            if (e1.Length > 0 && DocumentValidator.IsValidGtin(e1)) return e1;
            var e2 = EanTrib.Trim();
            if (e2.Length > 0 && DocumentValidator.IsValidGtin(e2)) return e2;
            return null;
        }
    }

    private sealed record ParsedNfeParty(
        string Cnpj,
        string Cpf,
        string Name,
        string TradeName,
        string Ie,
        string Street,
        string Number,
        string Complement,
        string District,
        string CityCode,
        string City,
        string State,
        string ZipCode,
        string Phone)
    {
        public string Document() => Cnpj.Trim().Length > 0 ? Cnpj.Trim().ToUpperInvariant() : Cpf.Trim();
    }

    private sealed record ParsedNfe(
        string Key,
        string Number,
        string Series,
        string IssuedAt,
        string IssueDate,
        string ProductsTotal,
        string Freight,
        string DiscountTotal,
        string Total,
        ParsedNfeParty Emit,
        ParsedNfeParty Dest,
        List<ParsedNfeDet> Det)
    {
        public string? IssueDay() => ExtractDate(IssuedAt) ?? ExtractDate(IssueDate);

        public (decimal Freight, decimal Other) Costs()
        {
            var freight = ParseAmount(Freight);
            var other = ParseAmount(Total) - ParseAmount(ProductsTotal) + ParseAmount(DiscountTotal) - freight;
            return (Round(freight, 2), Round(Math.Max(other, 0m), 2));
        }
    }

    private sealed record PurchaseOrderPdfContext(
        CrudRecord Order,
        string CompanyName,
        string CompanyDoc,
        string? CompanyPhone,
        string? CompanyEmail,
        string? CompanyAddress,
        string? StoreName,
        string SupplierName,
        string SupplierDoc,
        string? SupplierPhone,
        string? SupplierEmail,
        string? SupplierAddress,
        string? PaymentTermName,
        Dictionary<Guid, (string Sku, string Unit)> ProductMeta);
}

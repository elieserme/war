using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed record InvoiceInput(string Xml, Guid? SupplierId = null, Guid? WarehouseId = null,
    Guid? PaymentTermId = null, bool GeneratePayable = true, InvoiceMatch[]? Items = null, string? Notes = null,
    Guid? PurchaseOrderId = null, Guid? FinancialCategoryId = null, Guid? Id = null);
internal sealed record InvoiceMatch(int Number, Guid ProductId, Guid? PackageId = null, decimal? Quantity = null,
    decimal? NewSalePrice = null, Guid? PurchaseOrderItemId = null, Batch[]? Lots = null, OrderShare[]? Allocations = null);

internal sealed partial class PurchasingService
{
    /// <summary>Checks the invoice access key before using it to identify an import.</summary>
    private static bool ValidKey(string key)
    {
        if (key.Length != 44 || !key.All(char.IsAsciiDigit)) return false;
        int sum = 0;
        for (var i = 0; i < 43; i++) sum += (key[42-i] - '0') * (2 + i % 8);
        var digit = 11 - sum % 11;
        return key[43] - '0' == (digit >= 10 ? 0 : digit);
    }

    /// <summary>Parses the invoice XML for the purchase workflow.</summary>
    private static XElement ReadInvoice(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml) || xml.Length > 4_000_000) throw Invalid("xml");
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4_000_000
            });
            return XElement.Load(reader);
        }
        catch (XmlException) { throw Invalid("xml"); }
    }

    /// <summary>Previews or imports the supplier invoice after checking its identity and recipient.</summary>
    internal async Task<IResult> Invoice(InvoiceInput body, bool import)
    {
        PermitPurchase("receipt", "create");
        Require("partners.read");
        Require("products.read");
        string? fingerprint = null;
        if (import)
        {
            await Lock();
            if (body.Id is Guid operation)
            {
                if (!Ids.IsV7(operation)) throw Invalid("id");
                if (string.IsNullOrWhiteSpace(body.Xml) || body.Xml.Length > 4_000_000) throw Invalid("xml");
                fingerprint = PurchaseFingerprint(body);
                // Match the original input before consulting mutable supplier and product mappings.
                var prior = await DocumentsOf("receipt").SingleOrDefaultAsync(x => x.Id == operation, Ct);
                if (prior != null)
                {
                    if (prior.ActorId != db.Scope.ActorId || prior.Fingerprint != fingerprint)
                        throw Conflict("operation_conflict");
                    return Results.Ok(PurchaseView(prior));
                }
            }
        }
        var root = ReadInvoice(body.Xml);
        XNamespace ns = root.Name.Namespace;
        // Requires exactly one matching child in the invoice namespace.
        XElement One(XElement e, string name) => e.Elements(ns + name).Take(2).ToArray() is [var one] ? one : throw Invalid("xml");
        // Reads a required text field from the selected invoice element.
        string Get(XElement e, string name) => Text(One(e, name).Value, "xml");
        // Parses an invoice decimal with the field's precision and optionality.
        decimal Amount(XElement e, string name, int scale = 2, bool optional = false)
        {
            if (optional && e.Element(ns + name) == null) return 0;
            if (!decimal.TryParse(Get(e, name), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n))
                throw Invalid("xml");
            Number(n, "xml", scale);
            return n;
        }
        var nfe = root.Name.LocalName switch
        {
            "NFe" => root, "nfeProc" => One(root, "NFe"), _ => throw Invalid("xml")
        };
        var info = One(nfe, "infNFe");
        var key = (string?)info.Attribute("Id");
        if (key == null || !key.StartsWith("NFe", StringComparison.Ordinal) || !ValidKey(key[3..])) throw Invalid("invoiceKey");
        key = key[3..];
        if (root != nfe)
        {
            var protocol = One(One(root, "protNFe"), "infProt");
            if (Get(protocol, "cStat") is not ("100" or "150") || Get(protocol, "chNFe") != key) throw Invalid("protocol");
        }
        var ide = One(info, "ide");
        var number = Get(ide, "nNF");
        var series = Get(ide, "serie");
        var issue = Get(ide, "dhEmi");
        if (issue.Length < 10 || !DateOnly.TryParseExact(issue[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date)) throw Invalid("invoiceDate");
        var emit = One(info, "emit");
        var document = Get(emit, "CNPJ");
        if (key.Substring(6,14) != document || key.Substring(20,2) != "55" || key.Substring(22,3) != series.PadLeft(3,'0')
            || key.Substring(25,9) != number.PadLeft(9,'0')) throw Invalid("invoiceKey");
        var dest = Get(One(info, "dest"), "CNPJ");
        var company = await db.Companies.SingleAsync(x => x.TenantId == Tenant && x.Id == Company, Ct);
        if (dest != company.Document) throw Invalid("recipientDocument");
        var supplier = await Rows<Partner>().SingleOrDefaultAsync(x => x.Document == document, Ct);
        if (import && (supplier is not { Active: true, IsSupplier: true } ||
            body.SupplierId != null && body.SupplierId != supplier.Id)) throw Invalid("supplierId");
        var duplicate = await Purchases<Purchase>().AnyAsync(x => x.InvoiceKey == key && x.Status != "cancelled", Ct);
        if (import && duplicate) throw Conflict("duplicate_invoice");
        var details = info.Elements(ns + "det").Take(501).ToArray();
        if (details.Length is 0 or > 500 || import && (body.Items?.Length != details.Length || body.Items.Any(x => x == null)))
            throw Invalid("items");
        var preview = new List<object>();
        var items = new List<PurchaseItem>();
        decimal subtotal = 0, discounts = 0;
        var seen = new HashSet<int>();
        foreach (var det in details)
        {
            if (!int.TryParse((string?)det.Attribute("nItem"), out var line) || line <= 0 || !seen.Add(line)) throw Invalid("xml");
            var prod = One(det, "prod");
            var code = Get(prod, "cProd");
            var description = Get(prod, "xProd");
            var unit = Get(prod, "uCom");
            var barcode = (string?)prod.Element(ns + "cEAN");
            var quantity = Amount(prod, "qCom", 4);
            var gross = Amount(prod, "vProd");
            var discount = Amount(prod, "vDesc", optional: true);
            if (quantity <= 0 || gross < discount) throw Invalid("quantity");
            var cost = decimal.Round(gross / quantity, 4, MidpointRounding.AwayFromZero);
            subtotal += gross;
            discounts += discount;
            var pack = supplier == null ? null : await Purchases<SupplierCode>()
                .Where(x => x.SupplierId == supplier.Id && x.Code == code).Select(x => (Guid?)x.PackageId).SingleOrDefaultAsync(Ct);
            var match = pack != null ? "supplier_code" : "barcode";
            if (pack == null && barcode != null && Cnpj.IsValidGtin(barcode))
                pack = await Rows<Barcode>().Where(x => x.Code == barcode).Select(x => (Guid?)x.PackageId).SingleOrDefaultAsync(Ct);
            var product = pack == null ? null : await (from p in Rows<Package>()
                join v in Rows<Variant>() on p.VariantId equals v.Id
                join a in Rows<Product>() on v.ProductId equals a.Id
                join u in Rows<Unit>() on p.UnitId equals u.Id
                where p.Id == pack && p.Purchase && v.Active && a.Active
                select new { a.Id, a.Name, v.Sku, a.Barcode, salePrice = Money(v.SalePrice * p.Factor), unit = u.Code, packageId = p.Id })
                .SingleOrDefaultAsync(Ct);
            preview.Add(new { number = line, code, barcode, description, unit, quantity = Qty(quantity), unitCost = Qty(cost),
                discountAmount = Money(discount), total = Money(gross - discount), product, match = product == null ? null : match });
            if (!import) continue;
            var links = body.Items!.Where(x => x.Number == line).ToArray();
            if (links.Length != 1 || links[0].Quantity is decimal qty && qty != quantity || Cents(cost * quantity) != gross)
                throw Invalid("items");
            var link = links[0];
            items.Add(new(link.ProductId, quantity, cost, PackageId: link.PackageId ?? (link.ProductId == product?.Id ? pack : null),
                Description: description, SupplierSku: code, DiscountAmount: discount, PurchaseOrderItemId: link.PurchaseOrderItemId,
                Lots: link.Lots, Allocations: link.Allocations, UpdateSalePrice: link.NewSalePrice != null, NewSalePrice: link.NewSalePrice));
        }
        var totals = One(One(info, "total"), "ICMSTot");
        var freight = Amount(totals, "vFrete", optional: true);
        var insurance = Amount(totals, "vSeg", optional: true);
        var other = Amount(totals, "vOutro", optional: true);
        var total = Amount(totals, "vNF");
        if (Amount(totals, "vProd") != subtotal || Amount(totals, "vDesc", optional: true) != discounts ||
            total != subtotal - discounts + freight + insurance + other) throw Invalid("invoiceTotal");
        var existing = !import && duplicate && can("purchase_receipts.read")
            ? await DocumentsOf("receipt").SingleOrDefaultAsync(x => x.InvoiceKey == key && x.Status != "cancelled", Ct)
            : null;
        if (!import) return Results.Ok(new { body.Xml, key, number, series, issueDate = date, duplicate,
            receipt = existing == null ? null : new { existing.Id, code = PurchaseCode(existing), existing.Status },
            supplier = new { document, name = Get(emit, "xNome"), personType = "company", partnerId = supplier?.Id,
                partnerName = supplier?.Name, isSupplier = supplier?.IsSupplier ?? false },
            recipientDocument = dest, forThisCompany = true, productsTotal = Money(subtotal), discountAmount = Money(discounts),
            freightAmount = Money(freight), insuranceAmount = Money(insurance), otherCosts = Money(other), total = Money(total), items = preview });
        return await SavePurchase("receipt", new PurchaseInput(supplier!.Id, items.ToArray(), Id: body.Id, WarehouseId: body.WarehouseId,
            PaymentTermId: body.PaymentTermId, PurchaseOrderId: body.PurchaseOrderId, FreightAmount: freight,
            InsuranceAmount: insurance, OtherCosts: other, InvoiceNumber: number, InvoiceSeries: series, InvoiceKey: key,
            InvoiceDate: date, GeneratePayable: body.GeneratePayable, Notes: body.Notes, FinancialCategoryId: body.FinancialCategoryId),
            invoiceSnapshot: CaptureInvoice(info,emit,details,dest), invoiceFingerprint: fingerprint);
    }
}

using System.Text.Json;
using Decisao.Domain.Tax;
using System.Xml.Linq;
using Decisao.Api.Commercial;
using Decisao.Nfce;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalDocumentsService
{
    /// <summary>Resolves the fiscal operation code for the reverse flow.</summary>
    private static string ReturnCfop(string? original,bool interstate,bool purchase)
    {
        if (original != (interstate ? "6102" : "5102")) throw new Unsupported("cfop");
        return purchase ? (interstate ? "6202" : "5202") : (interstate ? "2202" : "1202");
    }

    /// <summary>Builds return lines from the recorded customer refund.</summary>
    private async Task<ReturnSource?> FromRefund(Issuer issuer,Guid id)
    {
        var store = issuer.StoreId;
        var sales = Sources(store);
        var refund = await db.Set<SaleReturn>().SingleOrDefaultAsync(x => x.TenantId == Tenant && x.CompanyId == CompanyId &&
            x.Id == id && sales.Any(s => s.Id == x.SaleId && s.Status == "completed"),Ct);
        if (refund == null) return null;
        var doc = await Rows<LocalDocument>(store).SingleOrDefaultAsync(x => x.SaleId == refund.SaleId &&
            x.Status == "validated" && x.Category == "goods",Ct);
        if (doc?.SignedXml == null || Digest(doc.SignedXml) != doc.Digest) throw new Unsupported("original");
        var key = (string?)XElement.Parse(doc.SignedXml).Element(XName.Get("infNFe","http://www.portalfiscal.inf.br/nfe"))?.Attribute("Id");
        var original = JsonSerializer.Deserialize<JsonElement>(doc.Snapshot);
        var profile = original.GetProperty("issuer");
        if (key is not { Length:47 } || key.Substring(9,14) != issuer.Cnpj ||
            profile.GetProperty("state").GetString() != issuer.State || profile.GetProperty("regime").GetString() != issuer.Regime)
            throw new Unsupported("issuer");
        var extra = original.GetProperty("nfe");
        var buyer = extra.GetProperty("buyer").Deserialize<Buyer>(Wire)!;
        var layout = extra.GetProperty("layout").Deserialize<Layout>(Wire)!;
        if (layout.CustomerAddress == null || original.GetProperty("customerDocument").GetString() is not string recipient)
            throw new Unsupported("recipient");
        var lines = original.GetProperty("items").EnumerateArray().Select((line,i) => (line,number:i+1))
            .ToDictionary(x => x.line.GetProperty("id").GetGuid());
        var items = new List<object>();
        var retained = new List<RetainedTax>();
        decimal total = 0,commercial = 0;
        foreach (var part in JsonSerializer.Deserialize<RefundAllocation[]>(refund.Lines)!)
        {
            if (!lines.Remove(part.SaleItemId,out var entry) || part.Before is not decimal before)
                throw new Unsupported("allocation");
            var originalProduct = entry.line.GetProperty("product").Deserialize<LineSnapshot>(Wire)!;
            var tax = entry.line.GetProperty("tax");
            var amounts = tax.GetProperty("input").GetProperty("amounts");
            var sold = amounts.GetProperty("quantity").GetDecimal();
            var end = before + part.Quantity;
            if (before < 0 || part.Quantity <= 0 || end > sold) throw new Unsupported("quantity");
            // Cumulative rounding follows the commercial refund, independent of fiscal issue order.
            // Allocates the original amount to the returned quantity.
            decimal Share(decimal value) => decimal.Round(value * end / sold,2,MidpointRounding.AwayFromZero)
                - decimal.Round(value * before / sold,2,MidpointRounding.AwayFromZero);
            var net = Share(entry.line.GetProperty("net").GetDecimal());
            var gross = Share(tax.GetProperty("gross").GetDecimal());
            var freight = Share(amounts.GetProperty("freight").GetDecimal());
            var other = amounts.TryGetProperty("other",out var cost) ? Share(cost.GetDecimal()) : 0;
            var unitPrice = amounts.GetProperty("unitPrice").GetDecimal();
            if (gross < net || decimal.Abs(gross - unitPrice * part.Quantity) > 0.01m) throw new Unsupported("rounding");
            var cfop = ReturnCfop(tax.GetProperty("rule").GetProperty("policy").GetProperty("cfop").GetString(),
                buyer.State != issuer.State,false);
            var product = originalProduct with { Quantity = part.Quantity,BaseQuantity = part.Quantity * originalProduct.Factor,
                UnitPrice = unitPrice,Total = gross };
            var components = tax.GetProperty("components").Deserialize<Breakdown[]>(Wire)!.Select(c =>
                c with { Basis = Share(c.Basis),Deduction = Share(c.Deduction),Amount = Share(c.Amount) }).ToArray();
            if (layout.Retained?.SingleOrDefault(r => r.SaleItemId == part.SaleItemId) is { } st)
            {
                var portion = st with { Basis = Share(st.Basis),SubstituteAmount = Share(st.SubstituteAmount),
                    RetainedAmount = Share(st.RetainedAmount) };
                if (!portion.Valid()) throw new Unsupported("retained");
                retained.Add(portion);
            }
            items.Add(new { id = part.SaleItemId,originalItem = entry.number,product,net,
                tax = new { input = new { amounts = new { part.Quantity,unitPrice,discount = gross-net,freight,other } },
                    gross,item = tax.GetProperty("item"),rule = new { policy = new { cfop } },components } });
            commercial += net;
            total += net + freight + other;
        }
        if (commercial != refund.Amount) throw new Unsupported("total");
        return new(doc.Id,key[3..],recipient,buyer,new Layout(layout.IssuerAddress,layout.CustomerAddress,
            Retained:retained.ToArray()),items,total);
    }

    /// <summary>Builds supplier return data from the original receipt.</summary>
    private async Task<ReturnSource?> FromReceipt(Issuer issuer,Guid id,Street address)
    {
        var purchases = db.Set<Purchase>().Where(x => x.TenantId == Tenant && x.CompanyId == CompanyId &&
            x.StoreId == issuer.StoreId);
        var returned = await purchases.SingleOrDefaultAsync(x => x.Id == id && x.Kind == "return" && x.Status == "confirmed",Ct);
        if (returned == null) return null;
        var receipt = await purchases.SingleOrDefaultAsync(x => x.Id == returned.OriginId && x.Kind == "receipt" && x.Status == "returned",Ct);
        if (receipt?.InvoiceSnapshot == null || receipt.InvoiceKey == null || receipt.Total != returned.Total ||
            receipt.FreightAmount != 0 || receipt.InsuranceAmount != 0 || receipt.OtherCosts != 0) throw new Unsupported("receipt");
        var invoice = JsonSerializer.Deserialize<ImportedInvoice>(receipt.InvoiceSnapshot)!;
        var lines = JsonSerializer.Deserialize<PurchaseLine[]>(receipt.Lines)!;
        if (invoice.Recipient != issuer.Cnpj || lines.Length != invoice.Items.Length ||
            !receipt.InvoiceKey.StartsWith(Regions.Code(invoice.State),StringComparison.Ordinal)) throw new Unsupported("invoice");
        var items = new List<object>();
        // Reconstructs a tax component for the returned portion.
        static object Component(string tax,string code) => new { tax,code,rate = 0,deduction = 0,amount = 0 };
        foreach (var (line,detail) in lines.Zip(invoice.Items))
        {
            if (detail.Unit != line.Unit || line.Factor != 1) throw new Unsupported("package");
            var cfop = ReturnCfop(detail.Cfop,invoice.State != issuer.State,true);
            var product = new { line.Sku,name = line.Description,line.Unit,line.Factor,barcode = (string?)null };
            var amounts = new { line.Quantity,unitPrice = line.UnitCost,discount = line.DiscountAmount,freight = 0 };
            var tax = new { input = new { amounts },gross = line.Total + line.DiscountAmount,
                item = new { detail.Origin,detail.Ncm,detail.Cest },rule = new { policy = new { cfop } },
                components = new[] { Component("icms",detail.Csosn),Component("pis",detail.Pis),Component("cofins",detail.Cofins) } };
            items.Add(new { line.Id,originalItem = detail.Number,product,net = line.Total,tax });
        }
        return new(null,receipt.InvoiceKey,receipt.InvoiceKey.Substring(6,14),new Buyer(invoice.State,1,false,invoice.Registration),
            new Layout(address,invoice.Address),items,receipt.Total);
    }
}

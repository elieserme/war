using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Nfce;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record ReturnInput(Guid Id,Guid SeriesId,Guid? SaleReturnId = null,Guid? PurchaseReturnId = null,
    Street? IssuerAddress = null,int FreightMode = 9);

internal sealed partial class FiscalDocumentsService
{
    private sealed record ReturnSource(Guid? OriginalId,string Key,string Recipient,Buyer Buyer,Layout Layout,
        List<object> Items,decimal Total);

    /// <summary>Checks access to the underlying purchase for a return.</summary>
    private bool CanReadPurchase() => can("purchase_receipts.read") && can("products.view_cost");

    /// <summary>Projects a fiscal return with its commercial source.</summary>
    private static object ReturnView(FiscalReturn row) => new { row.Id,row.OriginalId,row.SaleReturnId,row.PurchaseReturnId,
        row.CreatedAt,row.Digest,status = "validated",simulation = true,snapshot = JsonSerializer.Deserialize<JsonElement>(row.Snapshot) };

    /// <summary>Returns the fiscal return metadata or its XML under the same scope.</summary>
    internal async Task<IResult> ReadReturn(Guid store,Guid id,bool xml)
    {
        if (await Check(store,"read") is { } error) return error;
        var row = await Rows<FiscalReturn>(store).SingleOrDefaultAsync(x => x.Id == id,Ct);
        if (row == null) return Missing();
        if (row.PurchaseReturnId != null && !CanReadPurchase()) return Error(403,"forbidden");
        if (Digest(row.SignedXml) != row.Digest) return Error(409,"archive_mismatch");
        return xml ? Results.Content(row.SignedXml,"application/xml") : Results.Ok(ReturnView(row));
    }

    /// <summary>Creates a fiscal return from the original transaction and returned quantities.</summary>
    internal async Task<IResult> IssueReturn(Guid store,ReturnInput input)
    {
        if (await Check(store,"issue") is { } error) return error;
        if (input.PurchaseReturnId != null && !CanReadPurchase()) return Error(403,"forbidden");
        if (!Ids.IsV7(input.Id) || !Ids.IsV7(input.SeriesId) || input.SaleReturnId.HasValue == input.PurchaseReturnId.HasValue ||
            !Ids.IsV7(input.SaleReturnId ?? input.PurchaseReturnId!.Value) ||
            input.PurchaseReturnId.HasValue != (input.IssuerAddress != null) || input.FreightMode is not (0 or 1 or 2 or 3 or 4 or 9))
            return Error(422,"invalid_return");
        var request = JsonSerializer.Serialize(input,Wire);
        var rows = Rows<FiscalReturn>(store);
        var prior = await rows.SingleOrDefaultAsync(x => x.Id == input.Id,Ct);
        if (prior != null)
        {
            if (prior.Request != request || prior.ActorId != db.Scope.ActorId) return Error(409,"document_conflict");
            return Digest(prior.SignedXml) == prior.Digest ? Results.Ok(ReturnView(prior)) : Error(409,"archive_mismatch");
        }
        await CommercialLock();
        if (await db.Set<NumberReservation>().AnyAsync(x => x.TenantId == Tenant && x.CompanyId == CompanyId &&
                x.DocumentId == input.Id,Ct) || await Rows<LocalDocument>(store).AnyAsync(x => x.Id == input.Id,Ct))
            return Error(409,"document_conflict");
        if (await rows.AnyAsync(x => input.SaleReturnId != null && x.SaleReturnId == input.SaleReturnId ||
                input.PurchaseReturnId != null && x.PurchaseReturnId == input.PurchaseReturnId,Ct))
            return Error(409,"source_already_linked");
        var issuer = await Rows<Issuer>(store).SingleOrDefaultAsync(Ct);
        var series = await Rows<NumberSeries>(store).SingleOrDefaultAsync(x => x.Id == input.SeriesId,Ct);
        if (issuer == null || string.IsNullOrWhiteSpace(issuer.StateRegistration) || series is not
            { Model:55, TerminalId:null, Environment:"homologation" }) return Error(422,"invalid_return_series_or_issuer");
        try
        {
            var source = input.SaleReturnId is Guid refund ? await FromRefund(issuer,refund) :
                await FromReceipt(issuer,input.PurchaseReturnId!.Value,input.IssuerAddress!);
            if (source == null) return Missing();
            if (source.Buyer.State != issuer.State && input.FreightMode == 9) return Error(422,"invalid_return_transport");
            if (series.Reserve() is not int number) return Error(409,"series_exhausted");
            var now = DateTime.UtcNow;
            var issueDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now,Regions.Zone(issuer.State,issuer.Municipality)));
            var nfe = new { company.LegalName,source.Buyer,layout = source.Layout with { FreightMode = input.FreightMode },
                numericCode = RandomNumberGenerator.GetInt32(10000000,100000000).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            var snapshot = JsonSerializer.Serialize(new { simulation = true,model = "55",input.Id,input.SaleReturnId,
                input.PurchaseReturnId,issuer = View(issuer),issueDate,series.Series,number,nfe,referenceKey = source.Key,
                customerDocument = source.Recipient,source.Items,source.Total },Wire);
            var doc = new LocalDocument { Id = input.Id,TenantId = Tenant,CompanyId = CompanyId,StoreId = store,
                Model = "55",Category = "return",CreatedAt = now,Request = request,Snapshot = snapshot };
            if (await Sign(doc) is { } failure) return failure;
            db.Add(new NumberReservation { TenantId = Tenant,CompanyId = CompanyId,StoreId = store,SeriesId = series.Id,
                DocumentId = input.Id,Number = number,IssuerRevision = issuer.Revision });
            var row = new FiscalReturn { Id = input.Id,TenantId = Tenant,CompanyId = CompanyId,StoreId = store,
                ActorId = db.Scope.ActorId,SaleReturnId = input.SaleReturnId,PurchaseReturnId = input.PurchaseReturnId,
                OriginalId = source.OriginalId,CreatedAt = now,Request = request,Snapshot = snapshot,
                SignedXml = doc.SignedXml!,Digest = doc.Digest! };
            db.Add(row);
            return Results.Json(ReturnView(row),statusCode:201);
        }
        catch (Unsupported ex) { return Error(422,"unsupported_return_" + ex.Message); }
    }
}

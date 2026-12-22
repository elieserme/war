using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Decisao.Nfce;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record InvoiceEventInput(Guid Id,string Action,string Reason,bool GoodsNotDispatched = false);

internal sealed partial class FiscalDocumentsService
{
    /// <summary>Resolves the authorization evidence required for an invoice event.</summary>
    private static XElement? Authorization(LocalDocument doc,FiscalDispatch job)
    {
        if (job.Status != "authorized" || job.Protocol == null || job.ProtocolXml == null ||
            doc.SignedXml == null || job.Digest != doc.Digest || Digest(doc.SignedXml) != job.Digest) return null;
        XNamespace n = "http://www.portalfiscal.inf.br/nfe";
        XNamespace ds = "http://www.w3.org/2000/09/xmldsig#";
        var invoice = XElement.Parse(doc.SignedXml);
        var protocol = XElement.Parse(job.ProtocolXml);
        var info = protocol.Element(n+"infProt");
        var digest = invoice.Element(ds+"Signature")?.Element(ds+"SignedInfo")?.Element(ds+"Reference")?.Element(ds+"DigestValue");
        if (protocol.Name != n+"protNFe" || (string?)protocol.Attribute("versao") != "4.00" ||
            info == null || info.Element(n+"tpAmb")?.Value != "2" || info.Element(n+"cStat")?.Value is not ("100" or "150") ||
            info.Element(n+"chNFe")?.Value != job.AccessKey || info.Element(n+"nProt")?.Value != job.Protocol ||
            (string?)invoice.Element(n+"infNFe")?.Attribute("Id") != "NFe"+job.AccessKey ||
            digest == null || info.Element(n+"digVal")?.Value != digest.Value) return null;
        return info;
    }

    /// <summary>Combines an invoice with its processing evidence.</summary>
    internal async Task<IResult> Processed(Guid store,Guid id)
    {
        if (await Check(store,"read") is { } error) return error;
        var job = await Rows<FiscalDispatch>(store).SingleOrDefaultAsync(x => x.DocumentId == id && !x.IsReturn,Ct);
        var doc = await Rows<LocalDocument>(store).SingleOrDefaultAsync(x => x.Id == id && x.Model == "55",Ct);
        if (job == null || doc == null || job.ProtocolXml == null) return Missing();
        if (Authorization(doc,job) == null) return Error(409,"archive_mismatch");
        // Keep the original signed element untouched.
        var xml = $"""<nfeProc xmlns="http://www.portalfiscal.inf.br/nfe" versao="4.00">{doc.SignedXml}{job.ProtocolXml}</nfeProc>""";
        return Results.Content(xml,"application/xml");
    }

    /// <summary>Records the requested invoice event against its original document.</summary>
    internal async Task<IResult> InvoiceEvent(Guid store,Guid id,InvoiceEventInput input)
    {
        if (await Check(store,"manage") is { } error) return error;
        var cancel = input.Action == "cancel";
        if (cancel && !can("sales.cancel")) return Error(403,"forbidden");
        if (!Ids.IsV7(input.Id) || input.Action is not ("cancel" or "correct") ||
            input.Reason is not { Length: >= 15 } reason || reason.Length > (cancel ? 255 : 1000) ||
            reason.Trim() != reason || reason.Any(char.IsControl) || cancel != input.GoodsNotDispatched)
            return Error(422,"invalid_invoice_event");
        var action = cancel ? "nfe_cancel" : "nfe_correct";
        var events = Rows<DocumentEvent>(store);
        var prior = await events.SingleOrDefaultAsync(e => e.Id == input.Id,Ct);
        if (prior != null)
            return prior.DocumentId == id && prior.ActorId == db.Scope.ActorId && prior.Action == action && prior.Reason == reason
                ? Results.Ok(new { input.Id,documentId = id }) : Error(409,"event_conflict");
        var job = await Rows<FiscalDispatch>(store).SingleOrDefaultAsync(x => x.DocumentId == id && !x.IsReturn && x.Authorizer == "SP",Ct);
        var doc = await Rows<LocalDocument>(store).SingleOrDefaultAsync(x => x.Id == id && x.Model == "55",Ct);
        if (doc == null || job == null) return Missing();
        if (doc.Status != "validated" || Authorization(doc,job) is not { } info) return Error(409,"authorization_required");
        await CommercialLock();
        if (!await Sources(store).AnyAsync(x => x.Id == doc.SaleId && x.Status == "completed" && x.ReturnedAmount == 0,Ct) ||
            await Rows<FiscalReturn>(store).AnyAsync(x => x.OriginalId == id,Ct)) return Error(409,"source_changed");
        var history = events.Where(e => e.DocumentId == id && (e.Action == "nfe_cancel" || e.Action == "nfe_correct"));
        var last = await history.OrderByDescending(e => e.Revision).FirstOrDefaultAsync(Ct);
        if (last?.Status is "pending" or "lookup" or "review") return Error(409,"event_unresolved");
        var sequence = cancel ? 1 : 1 + await history.CountAsync(e => e.Action == "nfe_correct" && e.Status == "accepted",Ct);
        if (sequence > 20) return Error(409,"correction_limit");
        var now = DateTimeOffset.UtcNow;
        if (!DateTimeOffset.TryParseExact(info.Element(info.Name.Namespace+"dhRecbto")?.Value,"yyyy-MM-dd'T'HH:mm:sszzz",
            CultureInfo.InvariantCulture,DateTimeStyles.None,out var authorized) || now < authorized ||
            cancel && now >= authorized.AddHours(24)) return Error(409,"cancellation_window_unavailable");
        string? xml = null;
        if (await Sign(doc,(cert,key) => xml = cancel ? NfeWriter.Cancel(job.AccessKey,job.Protocol!,reason,now,cert,key)
            : NfeWriter.Correct(job.AccessKey,sequence,reason,now,cert,key)) is { } failure) return failure;
        var packet = new InvoiceEnvelope(xml!,Digest(xml!),sequence,cancel ? authorized.UtcDateTime.AddHours(24) : null);
        db.Add(new DocumentEvent { Id = input.Id,DocumentId = id,StoreId = store,TenantId = Tenant,CompanyId = CompanyId,
            Revision = ++doc.Revision,ActorId = db.Scope.ActorId,Action = action,Status = "pending",Reason = reason,
            Request = JsonSerializer.Serialize(packet) });
        return Results.Json(new { input.Id,documentId = id,sequence },statusCode:202);
    }
}

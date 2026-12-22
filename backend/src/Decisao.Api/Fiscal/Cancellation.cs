using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Nfce;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record CancelInput(Guid Id,string Reason,bool GoodsNotDispatched);

internal sealed partial class FiscalDocumentsService
{
    /// <summary>Requests cancellation of an authorized retail document without voiding the sale.</summary>
    internal async Task<IResult> CancelRetail(Guid store,Guid id,CancelInput input)
    {
        if (await Check(store,"manage") is { } error) return error;
        if (!can("sales.cancel")) return Error(403,"forbidden");
        if (!Ids.IsV7(input.Id) || !input.GoodsNotDispatched ||
            input.Reason is not { Length: >= 15 and <= 255 } reason || reason.Trim() != reason ||
            reason.Any(char.IsControl)) return Error(422,"invalid_cancellation");
        var request = JsonSerializer.Serialize(input,Wire);
        var prior = await Rows<DocumentEvent>(store).SingleOrDefaultAsync(x => x.Id == input.Id,Ct);
        if (prior != null)
            return prior.Action == "cancel_sp65" && prior.DocumentId == id && prior.ActorId == db.Scope.ActorId &&
                prior.Request == request ? Results.Ok(new { input.Id,documentId = id }) : Error(409,"event_conflict");
        var job = await Rows<FiscalDispatch>(store).SingleOrDefaultAsync(x => x.DocumentId == id && x.Authorizer == "SP65",Ct);
        if (job == null) return Missing();
        if (job.Status != "authorized" || job.Protocol == null || job.ProtocolXml == null || job.CancelStatus != null)
            return Error(409,"cancellation_unavailable");
        var doc = await Rows<LocalDocument>(store).SingleAsync(x => x.Id == id,Ct);
        await CommercialLock();
        if (!await Sources(store).AnyAsync(x => x.Id == doc.SaleId && x.Status == "completed" && x.ReturnedAmount == 0,Ct) ||
            await Rows<FiscalReturn>(store).AnyAsync(x => x.OriginalId == id,Ct))
            return Error(409,"source_changed");
        if (doc.SignedXml == null || doc.Digest != job.Digest || Digest(doc.SignedXml) != job.Digest)
            return Error(409,"archive_mismatch");
        XNamespace ns = "http://www.portalfiscal.inf.br/nfe";
        var info = XElement.Parse(job.ProtocolXml).Element(ns+"infProt");
        var now = DateTimeOffset.UtcNow;
        if (info?.Element(ns+"chNFe")?.Value != job.AccessKey || info.Element(ns+"nProt")?.Value != job.Protocol ||
            !DateTimeOffset.TryParseExact(info.Element(ns+"dhRecbto")?.Value,"yyyy-MM-dd'T'HH:mm:sszzz",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var authorized) ||
            now < authorized || now >= authorized.AddMinutes(30)) return Error(409,"cancellation_window_unavailable");
        string? xml = null;
        if (await Sign(doc,(cert,key) => xml = NfeWriter.Cancel(job.AccessKey,job.Protocol,reason,now,cert,key))
            is { } failure) return failure;
        Record(doc,input.Id,"cancel_sp65",request,reason);
        job.CancelStatus = "pending";
        job.CancelXml = xml;
        job.CancelDigest = Digest(xml!);
        job.CancelNext = now.UtcDateTime;
        job.CancelUntil = authorized.UtcDateTime.AddMinutes(30);
        return Results.Json(new { input.Id,documentId = id },statusCode:202);
    }

    /// <summary>Reads the state of a fiscal cancellation request.</summary>
    internal async Task<IResult> Cancellation(Guid store,Guid id)
    {
        if (await Check(store,"read") is { } error) return error;
        var job = await Rows<FiscalDispatch>(store).SingleOrDefaultAsync(x => x.DocumentId == id &&
            x.Authorizer == "SP65" && x.CancelStatus != null,Ct);
        if (job == null) return Missing();
        return Results.Ok(new { job.DocumentId,job.AccessKey,status = job.CancelStatus,code = job.CancelCode,
            attempts = job.CancelAttempts,protocol = job.CancelProtocol,signedXml = job.CancelXml,
            digest = job.CancelDigest,replyXml = job.CancelReply,environment = "homologation" });
    }
}

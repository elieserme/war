using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record RecheckInput(Guid Id,string Reason);

internal sealed partial class FiscalDocumentsService
{
    private const string RecheckAction = "recheck_sp65";
    private const string InvoiceRecheck = "recheck_55";

    /// <summary>Identifies failures for which a status lookup is supported.</summary>
    private static bool Recoverable(string? code) =>
        code is "217" or "204" or "539" or "103" or "105" or "999" or "exchange_failed";

    /// <summary>Queries the recorded follow-up events for this establishment.</summary>
    private IQueryable<DocumentEvent> Rechecks(Guid store) =>
        Rows<DocumentEvent>(store).Where(x => (x.Action == RecheckAction || x.Action == InvoiceRecheck));

    /// <summary>Shows outstanding retail submissions that need operator attention.</summary>
    internal async Task<IResult> RetailIssues(Guid store,Guid? after)
    {
        if (await Check(store,"read") is { } error) return error;
        var events = Rechecks(store);
        var jobs = Rows<FiscalDispatch>(store).Where(x => x.Authorizer == "SP65" &&
            (x.Status == "review" || x.Status == "rejected" || x.Status == "lookup" ||
                x.CancelStatus != null && x.CancelStatus != "cancelled"));
        if (after is Guid cursor) jobs = jobs.Where(x => x.DocumentId.CompareTo(cursor) > 0);
        var rows = await (from j in jobs
            join d in Rows<LocalDocument>(store) on j.DocumentId equals d.Id
            orderby j.DocumentId
            select new { j.DocumentId,d.SaleId,j.AccessKey,j.Status,j.Code,j.Attempts,j.CancelStatus,j.CancelCode,j.CancelAttempts,
                rechecked = events.Any(e => e.DocumentId == j.DocumentId) }).Take(101).ToArrayAsync(Ct);
        return Results.Ok(new { items = rows.Take(100).Select(x => new { x.DocumentId,x.SaleId,x.AccessKey,
            x.Status,x.Code,x.Attempts,x.CancelStatus,x.CancelCode,x.CancelAttempts,canRecheck = x.Status == "review" && Recoverable(x.Code) && !x.rechecked }),
            next = rows.Length > 100 ? (Guid?)rows[99].DocumentId : null });
    }

    /// <summary>Requests a status lookup without resending the signed document.</summary>
    internal async Task<IResult> Recheck(Guid store,Guid id,RecheckInput input)
    {
        if (await Check(store,"manage") is { } error) return error;
        if (!Ids.IsV7(input.Id) || input.Reason?.Trim() is not { Length: >= 10 and <= 500 } reason ||
            reason.Any(char.IsControl)) return Error(422,"invalid_recheck");
        var request = JsonSerializer.Serialize(input,Wire);
        var prior = await Rows<DocumentEvent>(store).SingleOrDefaultAsync(x => x.Id == input.Id,Ct);
        if (prior != null)
            return prior.DocumentId == id && (prior.Action == RecheckAction || prior.Action == InvoiceRecheck) && prior.ActorId == db.Scope.ActorId &&
                prior.Request == request ? Results.Ok(new { input.Id,documentId = id }) : Error(409,"event_conflict");
        var job = await Rows<FiscalDispatch>(store).SingleOrDefaultAsync(x => x.DocumentId == id && !x.IsReturn,Ct);
        if (job == null) return Missing();
        if (job.Status != "review" || !Recoverable(job.Code) || await Rechecks(store).AnyAsync(x => x.DocumentId == id,Ct))
            return Error(409,"recheck_unavailable");
        var doc = await Rows<LocalDocument>(store).SingleAsync(x => x.Id == id,Ct);
        if (doc.Status != "validated" || doc.SignedXml == null || doc.Digest != job.Digest ||
            Digest(doc.SignedXml) != job.Digest) return Error(409,"archive_mismatch");
        Record(doc,input.Id,doc.Model == "55" ? InvoiceRecheck : RecheckAction,request,reason);
        // One extra lookup-only cycle. Never return to pending or reset the reservation.
        job.Status = "lookup";
        job.Attempts = 0;
        job.NextAttempt = DateTime.UtcNow;
        return Results.Json(new { input.Id,documentId = id },statusCode:202);
    }

    /// <summary>Returns the receipt evidence for the linked retail dispatch.</summary>
    internal async Task<IResult> RetailReceipt(Guid store,Guid id)
    {
        if (await Check(store,"read") is { } error) return error;
        var job = await Rows<FiscalDispatch>(store).SingleOrDefaultAsync(x => x.DocumentId == id &&
            x.Authorizer == "SP65" && x.Status == "authorized" && x.CancelStatus != "cancelled",Ct);
        if (job == null) return Missing();
        var doc = await Rows<LocalDocument>(store).SingleOrDefaultAsync(x => x.Id == id && x.Model == "65",Ct);
        if (doc?.SignedXml == null || Digest(doc.SignedXml) != job.Digest) return Error(409,"archive_mismatch");
        return Results.Ok(new { doc.Id,doc.SaleId,doc.SignedXml,job.Digest,job.Protocol });
    }

    /// <summary>Queues a fiscal submission or reads its status and protocol for this store.</summary>
    internal async Task<IResult> Dispatch(Guid store,Guid id,bool enqueue,bool protocol = false)
    {
        if (await Check(store,enqueue ? "issue" : "read") is { } error) return error;
        var jobs = Rows<FiscalDispatch>(store);
        var job = await jobs.SingleOrDefaultAsync(x => x.DocumentId == id,Ct);
        var created = job == null;
        if (job == null)
        {
            if (!enqueue) return Missing();
            var issuer = await Rows<Issuer>(store).SingleOrDefaultAsync(Ct);
            if (issuer == null) return Missing();
            if (NfeJurisdiction.Find(issuer.State) is not { } route) return Error(422,"unsupported_dispatch_state");
            var doc = await Rows<LocalDocument>(store).SingleOrDefaultAsync(x => x.Id == id,Ct);
            string? xml,digest;
            if (doc != null)
            {
                if (doc.Model is not ("55" or "65") || doc.Status != "validated") return Error(409,"validated_nfe_required");
                await CommercialLock();
                if (!await Sources(store).AnyAsync(x => x.Id == doc.SaleId && x.Status == "completed" && x.ReturnedAmount == 0,Ct))
                    return Error(409,"source_changed");
                xml = doc.SignedXml;
                digest = doc.Digest;
            }
            else
            {
                var ret = await Rows<FiscalReturn>(store).SingleOrDefaultAsync(x => x.Id == id,Ct);
                if (ret == null) return Missing();
                if (ret.OriginalId == null || !await jobs.AnyAsync(x => x.DocumentId == ret.OriginalId &&
                    x.Status == "authorized",Ct)) return Error(409,"authorized_original_required");
                xml = ret.SignedXml;
                digest = ret.Digest;
            }
            if (xml == null || digest == null || SefazXml.Inspect(xml,digest,issuer.Cnpj) is not { } key ||
                NfeJurisdiction.DispatchRoute(key) is not { } selected || selected.State != route.State ||
                key.Substring(20,2) != (doc?.Model ?? "55"))
                return Error(409,"invalid_dispatch_archive");
            job = new FiscalDispatch { TenantId = Tenant,CompanyId = CompanyId,StoreId = store,DocumentId = id,
                AccessKey = key,Authorizer = selected.Authorizer,IsReturn = doc == null,Digest = digest };
            db.Add(job);
        }
        if (protocol) return job.ProtocolXml == null ? Missing() : Results.Content(job.ProtocolXml,"application/xml");
        var canRecheck = !job.IsReturn && job.Status == "review" && Recoverable(job.Code) &&
            !await Rechecks(store).AnyAsync(x => x.DocumentId == id,Ct);
        var events = await Rows<DocumentEvent>(store).Where(e => e.DocumentId == id &&
            (e.Action == "nfe_cancel" || e.Action == "nfe_correct")).OrderByDescending(e => e.Revision)
            .Select(e => new { e.Revision,e.Action,e.Status,e.Protocol,e.CreatedAt,e.Reason }).ToListAsync(Ct);
        var cancelled = events.Any(e => e.Action == "nfe_cancel" && e.Status == "accepted");
        return Results.Json(new { canRecheck,events,job.DocumentId,job.IsReturn,job.Authorizer,model = job.AccessKey.Substring(20,2),issuerState = NfeJurisdiction.DispatchRoute(job.AccessKey)?.State,job.AccessKey,
            status = cancelled || job.CancelStatus == "cancelled" ? "cancelled" : job.Status,job.CancelStatus,job.CancelProtocol,job.Attempts,job.Code,job.Protocol,
            job.CheckedAt,job.ServiceCode,nextAttempt = job.Status is "lookup" or "pending" ? (DateTime?)job.NextAttempt : null,
            environment = "homologation" },statusCode:created ? 202 : 200);
    }
}

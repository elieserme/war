using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalService
{
    internal async Task<IResult> RetailReceipt(Guid store,Guid id)
    {
        if (await Check(store,"read") is { } error) return error;
        var job = await Rows<FiscalDispatch>(store).SingleOrDefaultAsync(x => x.DocumentId == id &&
            x.Authorizer == "SP65" && x.Status == "authorized",Ct);
        if (job == null) return Missing();
        var doc = await Rows<LocalDocument>(store).SingleOrDefaultAsync(x => x.Id == id && x.Model == "65",Ct);
        if (doc?.SignedXml == null || Digest(doc.SignedXml) != job.Digest) return Error(409,"archive_mismatch");
        return Results.Ok(new { doc.Id,doc.SaleId,doc.SignedXml,job.Digest,job.Protocol });
    }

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
        return Results.Json(new { job.DocumentId,job.IsReturn,job.Authorizer,model = job.AccessKey.Substring(20,2),issuerState = NfeJurisdiction.DispatchRoute(job.AccessKey)?.State,job.AccessKey,job.Status,job.Attempts,job.Code,job.Protocol,
            job.CheckedAt,job.ServiceCode,nextAttempt = job.Status is "lookup" or "pending" ? (DateTime?)job.NextAttempt : null,
            environment = "homologation" },statusCode:created ? 202 : 200);
    }
}

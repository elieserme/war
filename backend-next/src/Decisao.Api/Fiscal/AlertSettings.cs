using Decisao.Domain;
using System.Text.Json;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalService
{
    internal async Task<IResult> AlertSettings(Guid store,FiscalPreferences? input=null)
    {
        if (await Check(store,"manage") is { } denied) return denied;
        if (!can("fiscal.read") || !can("sales.read") || !can("sales.view_all")) return Error(403,"forbidden");
        var target=AlertTarget(store);
        if (target==null) return Error(409,"alert_target_unavailable");
        var issuer=await Rows<Issuer>(store).SingleOrDefaultAsync(Ct);
        if (issuer==null) return Error(409,"issuer_required");
        var property=db.Entry(issuer).Property<string>(FiscalPreferences.Column);
        var policy=FiscalPreferences.Read(property.CurrentValue,target);
        if (input!=null)
        {
            if (input.Revision!=policy.Revision) return Error(409,"stale_alert_settings");
            if (!input.Valid(target)) return Error(422,"invalid_alert_settings");
            var before=policy;
            policy=input with {Revision=policy.Revision+1};
            db.Add(new AlertRecord {TenantId=Tenant,CompanyId=CompanyId,StoreId=store,Id=Ids.New(),
                ActorId=db.Scope.ActorId,CreatedAt=DateTime.UtcNow,Kind="settings",
                Settings=JsonSerializer.Serialize(new {before,after=policy},JsonSerializerOptions.Web)});
            property.CurrentValue=JsonSerializer.Serialize(policy);
        }
        http.Response.Headers.CacheControl="private, no-store";
        return Results.Ok(new {policy,allowed=target.Allowed,
            rules=FiscalNotice.Rules.Select(r=>new {key=r.Key,label=r.Value.Label,critical=r.Value.Critical}),
            timeZone="America/Sao_Paulo"});
    }

    private FiscalTarget? AlertTarget(Guid store)
    {
        var config=http.RequestServices.GetRequiredService<IConfiguration>();
        var matches=config.GetSection("FiscalAlerts:Targets").GetChildren().Where(s=>
            Guid.TryParse(s["TenantId"],out var tenant) && tenant==Tenant &&
            Guid.TryParse(s["CompanyId"],out var companyId) && companyId==CompanyId &&
            Guid.TryParse(s["StoreId"],out var site) && site==store).ToArray();
        if (matches.Length!=1) return null;
        var section=matches[0];
        var target=new FiscalTarget(Tenant,CompanyId,store,section["Recipient"]??"",section["MinimumPriority"]??"warning",
            section.GetSection("AdditionalRecipients").GetChildren().Select(s=>s.Value??"").ToArray());
        return target.Valid?target:null;
    }
}

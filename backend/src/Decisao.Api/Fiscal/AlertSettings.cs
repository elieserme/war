using Decisao.Domain.Commercial;
using Decisao.Domain;
using System.Text.Json;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalMonitoringService
{
    /// <summary>Builds the expiry notification options for the store.</summary>
    internal async Task<IResult> ExpiryOptions(Guid store,string? term)
    {
        if (await Check(store,"read") is { } denied) return denied;
        if (!can("fiscal.manage") || !can("stock.read") || !can("products.read") ||
            !can("sales.read") || !can("sales.view_all")) return Error(403,"forbidden");
        var q = term?.Trim().ToUpperInvariant() ?? "";
        if (q.Length > 100) return Error(422,"invalid_search");
        var products = await db.Set<Product>().Where(x=>x.TenantId==Tenant && x.CompanyId==CompanyId &&
            !x.Deleted && x.Tracking!="none" && (x.Name.ToUpper().Contains(q) || x.Sku.ToUpper().Contains(q)))
            .OrderBy(x=>x.Name).ThenBy(x=>x.Id).Take(50)
            .Select(x=>new {scope="product",x.Id,label=x.Sku+" · "+x.Name}).ToListAsync(Ct);
        var categories = await db.Set<Category>().Where(x=>x.TenantId==Tenant && x.CompanyId==CompanyId &&
            !x.Deleted && x.Name.ToUpper().Contains(q)).OrderBy(x=>x.Name).ThenBy(x=>x.Id).Take(50)
            .Select(x=>new {scope="category",x.Id,label=x.Name}).ToListAsync(Ct);
        return Results.Ok(new {products,categories});
    }

    /// <summary>Reads or updates the store's fiscal alert preferences.</summary>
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
        var stock = can("stock.read") && can("products.read");
        if (input!=null)
        {
            if (input.Revision!=policy.Revision) return Error(409,"stale_alert_settings");
            if (!input.Valid(target)) return Error(422,"invalid_alert_settings");
            if (!stock && (input.Categories.Contains(StockExpiry.Kind) || policy.Categories.Contains(StockExpiry.Kind) ||
                input.ExpiryWindows?.Length>0 || policy.ExpiryWindows?.Length>0)) return Error(403,"forbidden");
            if (input.ExpiryWindows is {Length:>0} windows)
            {
                var products=windows.Where(x=>x.Scope=="product").Select(x=>x.Id).ToArray();
                var categories=windows.Where(x=>x.Scope=="category").Select(x=>x.Id).ToArray();
                if (await db.Set<Product>().CountAsync(x=>x.TenantId==Tenant && x.CompanyId==CompanyId &&
                    !x.Deleted && products.Contains(x.Id),Ct)!=products.Length ||
                    await db.Set<Category>().CountAsync(x=>x.TenantId==Tenant && x.CompanyId==CompanyId &&
                    !x.Deleted && categories.Contains(x.Id),Ct)!=categories.Length)
                    return Error(422,"invalid_alert_settings");
            }
            var before=policy;
            policy=input with {Revision=policy.Revision+1};
            db.Add(new AlertRecord {TenantId=Tenant,CompanyId=CompanyId,StoreId=store,Id=Ids.New(),
                ActorId=db.Scope.ActorId,CreatedAt=DateTime.UtcNow,Kind="settings",
                Settings=JsonSerializer.Serialize(new {before,after=policy},JsonSerializerOptions.Web)});
            property.CurrentValue=JsonSerializer.Serialize(policy);
        }
        var configured = policy.ExpiryWindows ?? [];
        var configuredIds = configured.Select(x=>x.Id).ToArray();
        var labels = new Dictionary<Guid,string>();
        if (stock && configuredIds.Length>0)
        {
            labels = await db.Set<Product>().Where(x=>x.TenantId==Tenant && x.CompanyId==CompanyId &&
                configuredIds.Contains(x.Id)).ToDictionaryAsync(x=>x.Id,x=>x.Sku+" · "+x.Name,Ct);
            foreach (var category in await db.Set<Category>().Where(x=>x.TenantId==Tenant && x.CompanyId==CompanyId &&
                configuredIds.Contains(x.Id)).ToListAsync(Ct)) labels[category.Id]=category.Name;
        }
        http.Response.Headers.CacheControl="private, no-store";
        return Results.Ok(new {policy,labels,allowed=target.Allowed,
            rules=FiscalNotice.Rules.Where(r=>stock || r.Key!=StockExpiry.Kind).Select(r=>new {key=r.Key,label=r.Value.Label,critical=r.Value.Critical}),
            timeZone="America/Sao_Paulo"});
    }

    /// <summary>Resolves the destination for a fiscal notification.</summary>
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

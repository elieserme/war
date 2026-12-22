using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal sealed record FiscalAlertSettings(Guid WorkerId,FiscalTarget[] Targets)
{
    /// <summary>Reads the worker configuration for fiscal notifications.</summary>
    internal static FiscalAlertSettings Read(IConfiguration config)
    {
        var section=config.GetSection("FiscalAlerts");
        if (!section.GetValue<bool>("Enabled")) return new(Guid.Empty,[]);
        var worker=section.GetValue<Guid>("WorkerId");
        var targets=section.GetSection("Targets").GetChildren().Select(s=>new FiscalTarget(
            s.GetValue<Guid>("TenantId"),s.GetValue<Guid>("CompanyId"),s.GetValue<Guid>("StoreId"),
            s["Recipient"]??"",s["MinimumPriority"]??"warning",
            s.GetSection("AdditionalRecipients").GetChildren().Select(x=>x.Value??"").ToArray())).ToArray();
        if (!config.GetValue<bool>("Mail:Enabled") || worker==Guid.Empty || targets.Length==0 ||
            targets.Any(t=>!t.Valid) || targets.DistinctBy(t=>(t.TenantId,t.CompanyId,t.StoreId)).Count()!=targets.Length)
            throw new InvalidOperationException("Check FiscalAlerts targets, WorkerId and Mail:Enabled.");
        return new(worker,targets);
    }
}

/// <summary>Scans the configured alert targets without depending on an interactive user session.</summary>
internal sealed class FiscalAlertWorker(FiscalAlertSettings settings,IServiceScopeFactory scopes,
    IConfiguration config,ILogger<FiscalAlertWorker> log) : BackgroundService
{
    /// <summary>Runs fiscal alert scans until host shutdown.</summary>
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var path=config["Mail:KeyDirectory"] ?? throw new InvalidOperationException("Missing Mail:KeyDirectory");
        var protector=DataProtectionProvider.Create(new DirectoryInfo(path)).CreateProtector(MailMessageData.Purpose);
        using var timer=new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            foreach (var target in settings.Targets)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var services=scopes.CreateScope();
                    var session=services.ServiceProvider.GetRequiredService<CompanySession>();
                    var scanner=new FiscalNotifications(session,TimeProvider.System);
                    var count=await scanner.Scan(target,settings.WorkerId,value=>protector.Protect(value),ct);
                    if (count>0) log.LogInformation("Queued {Count} fiscal notifications",count);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning("Fiscal notification scan failed ({Type})",ex.GetType().Name);
                }
            }
        } while (await timer.WaitForNextTickAsync(ct));
    }
}

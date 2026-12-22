using System.Text;
using Decisao.Infrastructure;
using Decisao.Infrastructure.References;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>Schedules fiscal reference checks independently of the sales and issuance request paths.</summary>
internal sealed class ReferenceWorker(IConfiguration config, IServiceScopeFactory scopes,
    ILogger<ReferenceWorker> log) : BackgroundService
{
    /// <summary>Periodically checks fiscal reference sources until the host stops.</summary>
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var section = config.GetSection("ReferenceMonitor");
        var worker = section.GetValue<Guid>("WorkerId");
        var targets = section.GetSection("Targets").GetChildren().Select(x => new ReferenceTarget(
            x.GetValue<Guid>("TenantId"),x.GetValue<Guid>("CompanyId"),x.GetValue<Guid>("StoreId"))).Distinct().ToArray();
        if (worker == Guid.Empty || targets.Length == 0 || targets.Any(x =>
            x.TenantId == Guid.Empty || x.CompanyId == Guid.Empty || x.StoreId == Guid.Empty))
            throw new InvalidOperationException("Check ReferenceMonitor WorkerId and Targets.");

        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        DateOnly? completed = null;
        do
        {
            var now = DateTimeOffset.UtcNow;
            var day = ReferenceHistory.Day(now);
            if (completed == day) continue;
            TaxReference[]? feed = null;
            try
            {
                var bytes = await ReferenceImport.Download(ct);
                var text = new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
                var rows = ReferenceImport.Ncm(text).Take(20001).ToArray();
                if (rows.Length == 0 || !new ReferenceCatalog(0,false,rows).Valid() ||
                    rows.Any(x => x.From > day || x.Until < day)) throw new FormatException();
                feed = rows;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("NCM download or validation failed ({Type})",ex.GetType().Name);
            }
            var success = feed != null;
            foreach (var target in targets)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var services = scopes.CreateScope();
                    var session = services.ServiceProvider.GetRequiredService<CompanySession>();
                    await ComplianceHistory.Capture(session,target,worker,now,ct);
                    await ReferenceHistory.Scan(session,target,worker,feed,now,ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    success = false;
                    log.LogWarning("Reference scan failed ({Type})",ex.GetType().Name);
                }
            }
            if (success) completed = day;
        } while (await timer.WaitForNextTickAsync(ct));
    }
}

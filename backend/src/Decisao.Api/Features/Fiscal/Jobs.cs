using System.Globalization;
using Decisao.Api.Common;
using Decisao.Api.Common.Mail;
using Decisao.Api.Common.Settings;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Fiscal;

/// <summary>The jobs of the fiscal emission, one replica at a time (advisory locks)</summary>
public static class FiscalJobs
{
    /// <summary>The advisory lock of the job of the documents</summary>
    public const long DocumentsLock = 1006;

    /// <summary>The advisory lock of the job of the certificates</summary>
    public const long CertificatesLock = 1005;

    /// <summary>The days before the expiry of a certificate when the owners are told; 0 is the day it expires</summary>
    private static readonly int[] Warnings = [30, 7, 1, 0];

    private sealed record Due(string Kind, string Tenant, Guid Id, DateTime At);

    /// <summary>Runs the work holding the session lock of the job; null when another replica holds it</summary>
    private static async Task<T?> Locked<T>(AppDbContext db, long key, Func<Task<T>> work, CancellationToken ct) where T : struct
    {
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            if (!await db.Sql.Scalar<bool>($"select pg_try_advisory_lock({key})", ct))
            {
                return null;
            }
            try
            {
                return await work();
            }
            finally
            {
                await db.Sql.Execute($"select pg_advisory_unlock({key})", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>
    /// The job of the documents (every 30 s): the pending and the cancelling whose time came, and
    /// the pending events (docs/11 §11.4), oldest first. Answers how many were checked.
    /// </summary>
    public static async Task<int> Poll(IServiceProvider services, DateTime now, CancellationToken ct = default)
    {
        if (!services.GetRequiredService<Acbr>().Enabled)
        {
            return 0;
        }
        var db = services.GetRequiredService<AppDbContext>();
        var scopes = services.GetRequiredService<IServiceScopeFactory>();
        var log = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(FiscalJobs));
        return await Locked(db, DocumentsLock, async () =>
        {
            var list = await db.Sql.Rows($"""
                -- all-tenants
                select * from (select 'document' as kind, tenant_id, id, next_check_at as at from fiscal_document
                where status in ('pending', 'cancelling') and next_check_at <= {now}
                union all select 'platform', company_id, id, next_check_at from platform_fiscal_document
                where status in ('pending', 'cancelling') and next_check_at <= {now}
                union all select 'event', tenant_id, id, next_check_at from fiscal_event
                where status = 'pending' and next_check_at <= {now}) d order by at limit 50
                """, r => new Due(r.GetString(0), r.GetString(1), r.GetGuid(2), r.GetDateTime(3)), ct);
            var checkedCount = 0;
            foreach (var d in list)
            {
                try
                {
                    // Each in a scope of its own: its transactions are not the one that holds the lock
                    await using var scope = scopes.CreateAsyncScope();
                    var fiscal = scope.ServiceProvider.GetRequiredService<FiscalService>();
                    if (d.Kind == "event")
                    {
                        await fiscal.CheckEvent(d.Tenant, d.Id, null, now, ct);
                    }
                    else
                    {
                        await fiscal.Check(d.Kind == "platform", d.Tenant, d.Id, null, now, ct);
                    }
                    checkedCount++;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.LogWarning(e, "Fiscal poll failed: {Kind} {Id}", d.Kind, d.Id);
                }
            }
            return checkedCount;
        }, ct) ?? 0;
    }

    /// <summary>
    /// The job of the certificates (hourly): an e-mail to the owners 30, 7 and 1 day before the
    /// expiry and on the day. Answers how many e-mails were enqueued.
    /// </summary>
    public static async Task<int> Certificates(AppDbContext db, AppSettings settings, DateTime now, CancellationToken ct = default) =>
        await Locked(db, CertificatesLock, async () =>
        {
            var until = now.AddDays(31);
            var list = await db.Sql.Rows($"""
                -- all-tenants
                select f.tenant_id, c.trade_name, f.certificate_valid_until, f.certificate_warned_days
                from fiscal_settings f join company c on c.id = f.tenant_id
                where f.certificate_valid_until is not null and f.certificate_valid_until < {until} and c.status = 'active'
                    and (f.certificate_warned_days is null or f.certificate_warned_days > 0)
                order by f.tenant_id
                """, r => (TenantId: r.GetString(0), TradeName: r.GetString(1), Until: r.GetDateTime(2),
                    CertificateWarnedDays: r.IsDBNull(3) ? (short?)null : r.GetInt16(3)), ct);
            var sent = 0;
            foreach (var d in list)
            {
                // The nearest warning reached (0 once expired); the ones before it, not sent, are skipped
                var left = FiscalService.DaysLeft(d.Until, now);
                var level = now >= d.Until ? 0 : Warnings.Where(w => w > 0 && left <= w).DefaultIfEmpty(-1).Min();
                if (level < 0 || (d.CertificateWarnedDays is { } warned && warned <= level))
                {
                    continue;
                }
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await db.Sql.Execute($"update fiscal_settings set certificate_warned_days = {(short)level} where tenant_id = {d.TenantId}", ct);
                var owners = await db.Sql.Rows($"""
                    select u.name, u.email from user_company uc join custom_user u on u.id = uc.user_id
                    where uc.company_id = {d.TenantId} and uc.status = 'active' and 'owner' = any(uc.roles) and u.blocked_at is null
                    order by u.email
                    """, r => (Name: r.GetString(0), Email: r.GetString(1)), ct);
                foreach (var o in owners)
                {
                    await MailOutbox.Enqueue(db, d.TenantId, o.Email, level == 0 ? "certificate_expired" : "certificate_expiring",
                        new Dictionary<string, string>
                        {
                            ["name"] = o.Name, ["company"] = d.TradeName, ["days"] = Math.Max(left, 0).ToString(CultureInfo.InvariantCulture),
                            ["validUntil"] = Clock.Local(d.Until).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                            ["link"] = settings.WebUrl + "/settings/fiscal",
                        });
                }
                await tx.CommitAsync(ct);
                sent += owners.Count;
            }
            return sent;
        }, ct) ?? 0;
}

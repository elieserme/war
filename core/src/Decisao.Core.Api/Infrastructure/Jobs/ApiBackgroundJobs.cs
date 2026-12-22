using Decisao.Core.Api.Features.Billing;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Logging;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Jobs;

/// <summary>
/// Periodic maintenance jobs coordinated across replicas with non-blocking PostgreSQL advisory locks
/// (pg_try_advisory_lock). Zero reflection / AOT safe.
/// </summary>
public sealed class ApiBackgroundJobs : BackgroundService
{
    public const long LockKeyQuoteExpiration = 2001;
    public const long LockKeyTokenCleanup = 2002;
    public const long LockKeyCertificateMonitor = 2003;

    private const long LockKeyBilling = 2004;
    private readonly AppSettings _settings;
    private readonly NpgsqlDataSource _dataSource;
    private readonly ILogger<ApiBackgroundJobs> _logger;

    public ApiBackgroundJobs(NpgsqlDataSource dataSource, ILogger<ApiBackgroundJobs> logger, AppSettings settings)
    {
        _dataSource = dataSource;
        _logger = logger;
        _settings = settings;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Delay initial run so startup/readiness is unaffected
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            await RunWithAdvisoryLockAsync("InvoiceCycle", LockKeyBilling, InvoiceCycleAsync, stoppingToken);
            await RunWithAdvisoryLockAsync("ExpireQuotes", LockKeyQuoteExpiration, ExpireQuotesAsync, stoppingToken);
            await RunWithAdvisoryLockAsync("PurgeExpiredTokens", LockKeyTokenCleanup, PurgeExpiredTokensAsync, stoppingToken);
            await RunWithAdvisoryLockAsync("MonitorCertificates", LockKeyCertificateMonitor, MonitorCertificatesAsync, stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task<int> InvoiceCycleAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var companies = new List<string>();
        await using var due = new NpgsqlCommand("""
            select company_id from subscription
            where status <> 'canceled' and coalesce(period_end, trial_ends_at) <= $1
            order by company_id
            """, conn);
        due.Parameters.AddWithValue(now.AddDays(_settings.BillingInvoiceDaysBefore));
        await using (var rows = await due.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct)) companies.Add(rows.GetString(0));

        var completed = 0;
        foreach (var company in companies)
        {
            try
            {
                await BillingParityEndpoints.RunInvoiceCycleAsync(conn, _settings, company, now, ct);
                completed++;
            }
            catch (PostgresException ex) when (!ct.IsCancellationRequested)
            {
                ApiLog.BackgroundJobFailed(_logger, ex, "InvoiceCycle");
            }
        }
        return completed;
    }

    private async Task RunWithAdvisoryLockAsync(
        string jobName,
        long lockKey,
        Func<NpgsqlConnection, CancellationToken, Task<int>> work,
        CancellationToken ct)
    {
        try
        {
            await using var conn = await _dataSource.OpenConnectionAsync(ct);
            await using var lockCmd = new NpgsqlCommand("select pg_try_advisory_lock($1)", conn);
            lockCmd.Parameters.AddWithValue(lockKey);
            var acquired = (bool)(await lockCmd.ExecuteScalarAsync(ct) ?? false);
            if (!acquired)
                return;

            try
            {
                var affected = await work(conn, ct);
                if (affected > 0)
                    ApiLog.BackgroundJobCompleted(_logger, jobName, affected);
            }
            finally
            {
                await using var unlockCmd = new NpgsqlCommand("select pg_advisory_unlock($1)", conn);
                unlockCmd.Parameters.AddWithValue(lockKey);
                await unlockCmd.ExecuteNonQueryAsync(CancellationToken.None);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown
        }
        catch (Exception ex)
        {
            ApiLog.BackgroundJobFailed(_logger, ex, jobName);
        }
    }

    private static async Task<int> ExpireQuotesAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            update active_sales_order o
            set status = 'expired', updated_at = now(), updated_by = null
            from public.company c
            where o.company_uuid = c.company_uuid and c.status = 'active' and c.deleted_at is null
              and o.deleted_at is null and o.status = 'quote'
              and valid_until is not null
              and valid_until < (now() at time zone 'America/Sao_Paulo')::date
            """, conn);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<int> PurgeExpiredTokensAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var total = 0;
        await using (var cmd = new NpgsqlCommand(
            "delete from refresh_token where expires_at < now() - interval '7 days'", conn))
            total += await cmd.ExecuteNonQueryAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            "delete from password_reset_token where expires_at < now() - interval '7 days'", conn))
            total += await cmd.ExecuteNonQueryAsync(ct);

        await using (var cmd = new NpgsqlCommand(
            "delete from platform_session where expires_at < now() - interval '7 days'", conn))
            total += await cmd.ExecuteNonQueryAsync(ct);

        return total;
    }

    private async Task<int> MonitorCertificatesAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select f.company_uuid::text,
                   greatest(0, extract(day from (certificate_valid_until - now()))::int) as days_left
            from fiscal_settings f, public.company c
            where f.company_uuid = c.company_uuid and c.deleted_at is null and c.status = 'active'
              and f.deleted_at is null and certificate_valid_until is not null
              and certificate_valid_until <= now() + interval '30 days'
            """, conn);

        var count = 0;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            ApiLog.CertificateExpiringSoon(_logger, r.GetString(0), r.GetInt32(1));
            count++;
        }
        return count;
    }
}

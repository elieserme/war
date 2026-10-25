using Decisao.Api.Mail;
using Decisao.Api.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Npgsql;

namespace Decisao.Api.Core;

public static class AppDbOptions
{
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, NpgsqlDataSource data) =>
        options.UseNpgsql(data, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history"));
}

// For dotnet ef: the model needs no live database
public sealed class DesignTimeAppDb : IDesignTimeDbContextFactory<AppDb>
{
    public AppDb CreateDbContext(string[] args)
    {
        var url = Environment.GetEnvironmentVariable("DATABASE_URL")
            ?? "Host=localhost;Port=5432;Database=decisao;Username=decisao;Password=decisao";
        var options = new DbContextOptionsBuilder<AppDb>();
        AppDbOptions.Configure(options, new NpgsqlDataSourceBuilder(url).EnableDynamicJson().Build());
        return new AppDb(options.Options, new Tenant());
    }
}

/// <summary>
/// The scheduled jobs (02 §12): the e-mail outbox every 10 s, the cleanup every hour and
/// the expiry of the quotes every hour. Every replica runs them; an advisory lock makes
/// only one do each run.
/// </summary>
public sealed class Jobs(MailWorker mail, NpgsqlDataSource data, ILogger<Jobs> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stopping) => Task.WhenAll(
        Every(TimeSpan.FromSeconds(10), mail.Send, stopping),
        Every(TimeSpan.FromHours(1), mail.Cleanup, stopping),
        Every(TimeSpan.FromHours(1), () => QuoteExpiry.Expire(data), stopping));

    private async Task Every(TimeSpan period, Func<Task> work, CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(period);
        do
        {
            try
            {
                await work();
            }
            catch (Exception e) when (!stopping.IsCancellationRequested)
            {
                log.LogError(e, "Job failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stopping).ConfigureAwait(false));
    }
}

// The readiness of the Quarkus API: the database answers
public static class Health
{
    public static async Task<IResult> Ready(NpgsqlDataSource data)
    {
        try
        {
            await using var command = data.CreateCommand("select 1");
            await command.ExecuteScalarAsync();
            return Results.Json(new { status = "UP", checks = new[] { new { name = "Database connections health check", status = "UP" } } });
        }
        catch (Exception)
        {
            return Results.Json(new { status = "DOWN", checks = new[] { new { name = "Database connections health check", status = "DOWN" } } },
                statusCode: 503);
        }
    }
}

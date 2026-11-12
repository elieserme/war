using System.Linq.Expressions;
using System.Reflection;
using Decisao.Api.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>
/// The database of the API: global tables (companies, users, tokens) and the company tables,
/// all in one schema with tenant_id leading their keys (tenant by discriminator). Every
/// company table has a query filter on the tenant of the request; a query that must cross
/// companies (jobs, the signin) says so with IgnoreQueryFilters. Under the filters, the
/// database keeps the same rule: row level security on the company tables, on the tenant of
/// the session (<see cref="Interceptors.TenantSession"/>).
/// </summary>
/// <remarks>
/// The contexts are pooled: each request rents one and gets its own tenant and audit trail
/// (<see cref="Rent"/>), so nothing of a request is left in the context of the next.
/// </remarks>
public sealed partial class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    /// <summary>The audit of the request, written by the AuditInterceptor in the save</summary>
    public AuditTrail Audit { get; private set; } = new();

    /// <summary>The company of the request, read by the query filters at each query</summary>
    public string CurrentTenantId => Tenant.TenantId;

    public TenantContext Tenant { get; private set; } = new();

    /// <summary>
    /// The app.tenant_id of the session of the open connection, as TenantSession last set it
    /// (null: unknown, set again with the next statement)
    /// </summary>
    internal string? SessionTenant { get; set; }

    /// <summary>A context of the pool for the scope (the request), with its tenant and audit</summary>
    public static AppDbContext Rent(IServiceProvider services)
    {
        var db = services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext();
        db.Tenant = services.GetRequiredService<TenantContext>();
        db.Audit = services.GetRequiredService<AuditTrail>();
        db.SessionTenant = null;
        return db;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("unaccent");
        modelBuilder.HasPostgresExtension("pg_trgm");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
        modelBuilder.HasDbFunction(typeof(AppDbContext).GetMethod(nameof(SearchText))!).HasName("search_text").HasSchema("public");
        var filter = typeof(AppDbContext).GetMethod(nameof(FilterByTenant), BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            if (typeof(ITenantEntity).IsAssignableFrom(entity.ClrType))
            {
                filter.MakeGenericMethod(entity.ClrType).Invoke(this, [modelBuilder]);
            }
        }
    }

    /// <summary>public.search_text: lower case without accents, what the search of the lists compares</summary>
    public static string SearchText(string? value) => throw new InvalidOperationException("SQL only");

    private void FilterByTenant<T>(ModelBuilder modelBuilder) where T : class, ITenantEntity
    {
        Expression<Func<T, bool>> sameTenant = e => e.TenantId == CurrentTenantId;
        modelBuilder.Entity<T>().HasQueryFilter(sameTenant);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        // timestamptz everywhere; DateTime values are UTC
        builder.Properties<DateTime>().HaveColumnType("timestamp with time zone");
        builder.Properties<DateTime?>().HaveColumnType("timestamp with time zone");
    }
}

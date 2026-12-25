using Decisao.Core.Api.Infrastructure.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

internal enum Change { Create, Update, Delete, Restore }

internal abstract class CatalogRow
{
    public Guid id { get; set; }
    public Guid tenant_id { get; set; }
    public Guid company_uuid { get; set; }
    public Guid? created_by { get; set; }
    public Guid? updated_by { get; set; }
    public DateTimeOffset? created_at { get; set; }
    public DateTimeOffset? updated_at { get; set; }
    public DateTimeOffset? deleted_at { get; set; }
}

internal sealed partial class CatalogContext(DbContextOptions<CatalogContext> options) : DbContext(options)
{
    private static readonly DbContextOptions<CatalogContext> Options =
        new DbContextOptionsBuilder<CatalogContext>().UseNpgsql()
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .AddInterceptors(CatalogAudit.Instance).Options;
    private static readonly PooledDbContextFactory<CatalogContext> Pool = new(Options, poolSize: 32);
    private static readonly bool UsePool = Environment.GetEnvironmentVariable("JIT_NO_POOL") != "1";
    internal Guid Tenant { get; private set; }
    internal Guid Company { get; private set; }
    internal DbWriteTx? Writer { get; private set; }

    internal static CatalogContext Open(NpgsqlConnection connection, Guid tenant, Guid company, DbWriteTx? writer = null)
    {
        if (tenant == Guid.Empty || company == Guid.Empty)
            throw new InvalidOperationException("Missing scope.");
        var db = UsePool ? Pool.CreateDbContext() : new CatalogContext(Options);
        db.Database.SetDbConnection(connection, contextOwnsConnection: false);
        db.Tenant = tenant;
        db.Company = company;
        db.Writer = writer;
        return db;
    }

    public override ValueTask DisposeAsync()
    {
        Tenant = Company = Guid.Empty;
        Writer = null;
        return base.DisposeAsync();
    }

    internal static bool Supports(ResourceSpec spec) =>
        spec.Table is "unit" or "brand" or "product_category" or "product";

    protected override void OnModelCreating(ModelBuilder builder)
    {
        Configure<UnitRow>(builder, "unit");
        Configure<PaymentRow>(builder, "payment_method");
        Configure<BrandRow>(builder, "brand");
        Configure<ModelRow>(builder, "brand_model");
        Configure<CategoryRow>(builder, "product_category");
        Configure<ProductRow>(builder, "product");
        var log = builder.Entity<BrandEvent>();
        log.ToTable("audit_logs");
        log.HasKey(x => new { x.company_uuid, x.id });
        log.Property(x => x.old_values).HasColumnType("jsonb");
        log.Property(x => x.new_values).HasColumnType("jsonb");
        log.HasQueryFilter(x => x.tenant_id == Tenant && x.company_uuid == Company);
    }

    private void Configure<T>(ModelBuilder builder, string table) where T : CatalogRow
    {
        var entity = builder.Entity<T>();
        entity.ToTable(table);
        entity.HasKey(x => new { x.company_uuid, x.id });
        entity.Property(x => x.tenant_id).IsConcurrencyToken();
        entity.Property(x => x.deleted_at).IsConcurrencyToken();
        entity.HasQueryFilter("Scope", x => x.tenant_id == Tenant && x.company_uuid == Company);
        entity.HasQueryFilter("Live", x => x.deleted_at == null);
    }

    internal static async Task SaveAsync(DbWriteTx tx, CrudRecord row, Change change, CancellationToken ct)
    {
        if (tx.Account is not Guid account || tx.Branch is not Guid branch || tx.ActorId == Guid.Empty)
            throw new InvalidOperationException("An authenticated write is required.");
        await using var db = Open(tx.Connection, account, branch, tx);
        await db.Database.UseTransactionAsync(tx.Transaction, ct);
        var entity = await (row.Spec.Table switch
        {
            "unit" => db.LoadAsync<UnitRow>(row.Id!.Value, change, ct),
            "brand" => db.LoadAsync<BrandRow>(row.Id!.Value, change, ct),
            "product_category" => db.LoadAsync<CategoryRow>(row.Id!.Value, change, ct),
            "product" => db.LoadAsync<ProductRow>(row.Id!.Value, change, ct),
            _ => throw new InvalidOperationException()
        });
        if (change is Change.Create or Change.Update)
        {
            var entry = db.Entry(entity);
            for (int i = 0; i < row.Values.Length; i++)
                entry.Property(row.Spec.Fields[i].SqlColumn).CurrentValue = row.Values[i];
        }
        else if (change == Change.Delete) db.Remove(entity);
        else entity.deleted_at = null;
        entity.updated_at = tx.Now;
        entity.updated_by = tx.ActorId;
        try
        {
            await db.SaveChangesAsync(ct);
            tx.NoteCatalog(row.Spec.Table);
        }
        catch (DbUpdateConcurrencyException) { throw new DbConflictException(); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw new DbConflictException();
        }
    }

    private async Task<CatalogRow> LoadAsync<T>(Guid id, Change change, CancellationToken ct) where T : CatalogRow, new()
    {
        if (change == Change.Create)
            return Add(new T { id = id, tenant_id = Tenant, company_uuid = Company,
                created_at = Writer!.Now, created_by = Writer.ActorId }).Entity;
        var query = Set<T>().AsTracking();
        if (change == Change.Restore)
            query = query.IgnoreQueryFilters(["Live"]).Where(x => x.deleted_at != null);
        return await query.SingleOrDefaultAsync(x => x.id == id, ct) ?? throw new DbConflictException();
    }
}

internal sealed class PaymentRow : CatalogRow
{
    public string name { get; set; } = null!;
    public string kind { get; set; } = null!;
    public Guid? financial_account_id { get; set; }
    public decimal fee_percent { get; set; }
    public int days_to_settle { get; set; }
    public short max_installments { get; set; }
    public bool generates_receivable { get; set; }
    public bool allows_change { get; set; }
    public bool active { get; set; }
}

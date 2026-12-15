using System.Data.Common;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage;

namespace Decisao.Desktop.Core.Data;

/// <summary>
/// The local database of a company (docs/12 §7): one SQLite file, in WAL (the sync writes while the
/// screens read). The schema comes from the EF migrations, applied by <see cref="Open"/>. A context is
/// short-lived and of one thread: the screens open one per operation and the sync keeps its own.
/// The mirrors are written with SQL (an upsert per row, <see cref="Sync.MirrorWriter"/>); the screens
/// read with LINQ or SQL, whichever is clearer (json_extract and json_each need SQL).
/// </summary>
public sealed class LocalDb(string file) : DbContext
{
    public string File { get; } = file;

    public DbSet<MetaRow> Meta => Set<MetaRow>();
    public DbSet<SyncStateRow> SyncState => Set<SyncStateRow>();
    public DbSet<OutboxRow> Outbox => Set<OutboxRow>();
    public DbSet<StoreRow> Stores => Set<StoreRow>();
    public DbSet<WarehouseRow> Warehouses => Set<WarehouseRow>();
    public DbSet<CategoryRow> Categories => Set<CategoryRow>();
    public DbSet<UnitRow> Units => Set<UnitRow>();
    public DbSet<BrandRow> Brands => Set<BrandRow>();
    public DbSet<PaymentMethodRow> PaymentMethods => Set<PaymentMethodRow>();
    public DbSet<PaymentTermRow> PaymentTerms => Set<PaymentTermRow>();
    public DbSet<ProductRow> Products => Set<ProductRow>();
    public DbSet<StockBalanceRow> StockBalances => Set<StockBalanceRow>();
    public DbSet<PartnerRow> Partners => Set<PartnerRow>();
    public DbSet<CashSessionRow> CashSessions => Set<CashSessionRow>();
    public DbSet<SalesOrderRow> SalesOrders => Set<SalesOrderRow>();
    public DbSet<ServiceOrderRow> ServiceOrders => Set<ServiceOrderRow>();
    public DbSet<FiscalDocumentRow> FiscalDocuments => Set<FiscalDocumentRow>();

    /// <summary>Opens the file, creating or migrating the schema first.</summary>
    public static LocalDb Open(string file)
    {
        var db = new LocalDb(file);
        try
        {
            var applied = db.Database.GetAppliedMigrations().ToList();
            if (applied.Except(db.Database.GetMigrations()).Any())
                throw new InvalidOperationException("O banco local é de uma versão mais nova do app.");
            // Tables without the history of the migrations: a file of another app (the Lazarus one had
            // the same names), on which Migrate would fail with "table already exists"
            if (applied.Count == 0 &&
                db.Scalar("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'") != "0")
                throw new InvalidOperationException($"O arquivo {file} não é um banco deste app (é do app Lazarus?): use outra pasta de dados.");
            db.Database.Migrate();
            db.Execute("PRAGMA journal_mode = WAL");
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    protected override void OnConfiguring(DbContextOptionsBuilder options) =>
        options.AddInterceptors(Fold.Function).UseSqlite(new SqliteConnectionStringBuilder
        {
            DataSource = File,
            Pooling = true,
            // How long a statement waits for a lock the other connection holds (busy_timeout)
            DefaultTimeout = 5,
        }.ToString());

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<MetaRow>().ToTable("meta").HasKey(e => e.Key);
        model.Entity<SyncStateRow>().ToTable("sync_state").HasKey(e => e.Entity);
        model.Entity<OutboxRow>(e =>
        {
            e.ToTable("outbox", t => t.HasCheckConstraint("ck_outbox_status", "status IN ('pending', 'sent', 'conflict')"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasDefaultValue("pending");
            e.HasIndex(x => new { x.Status, x.CreatedAt }).HasDatabaseName("ix_outbox_status");
            // The lists ask, for each record, whether it still waits to go up
            e.HasIndex(x => new { x.EntityId, x.Status }).HasDatabaseName("ix_outbox_entity");
        });
        Mirror<StoreRow>(model, "store");
        Mirror<WarehouseRow>(model, "warehouse");
        Mirror<CategoryRow>(model, "category");
        Mirror<UnitRow>(model, "unit");
        Mirror<BrandRow>(model, "brand");
        Mirror<PaymentMethodRow>(model, "payment_method");
        Mirror<PaymentTermRow>(model, "payment_term");
        Mirror<ProductRow>(model, "product");
        Mirror<StockBalanceRow>(model, "stock_balance");
        Mirror<PartnerRow>(model, "partner");
        Mirror<CashSessionRow>(model, "cash_session");
        Mirror<SalesOrderRow>(model, "sales_order");
        Mirror<ServiceOrderRow>(model, "service_order");
        model.Entity<FiscalDocumentRow>(e =>
        {
            e.ToTable("fiscal_document");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SaleId, x.CreatedAt }).HasDatabaseName("ix_fiscal_document_sale");
            e.HasIndex(x => x.Status).HasDatabaseName("ix_fiscal_document_status");
        });
        model.Entity<ProductRow>().HasIndex(x => x.Sku).HasDatabaseName("ix_product_sku");
        model.Entity<ProductRow>().HasIndex(x => x.Barcode).HasDatabaseName("ix_product_barcode");
        model.Entity<ProductRow>().HasIndex(x => x.Name).HasDatabaseName("ix_product_name");
        model.Entity<StockBalanceRow>().HasIndex(x => new { x.ProductId, x.WarehouseId }).HasDatabaseName("ix_stock_balance_product");
        model.Entity<PartnerRow>().HasIndex(x => x.Document).HasDatabaseName("ix_partner_document");
        model.Entity<SalesOrderRow>().HasIndex(x => new { x.StoreId, x.IssueDate }).HasDatabaseName("ix_sales_order_issue");
        model.Entity<ServiceOrderRow>().HasIndex(x => new { x.StoreId, x.Status }).HasDatabaseName("ix_service_order_status");

        // The names of the columns in snake_case, as in the API and the SQL of the screens
        foreach (var entity in model.Model.GetEntityTypes())
            foreach (var property in entity.GetProperties())
                property.SetColumnName(SnakeCase(property.Name));
    }

    static void Mirror<T>(ModelBuilder model, string table) where T : MirrorRow =>
        model.Entity<T>(e =>
        {
            e.ToTable(table);
            e.HasKey(x => x.Id);
        });

    internal static string SnakeCase(string name)
    {
        var s = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0)
                s.Append('_');
            s.Append(char.ToLowerInvariant(name[i]));
        }
        return s.ToString();
    }

    // The SQL of the screens and the sync, on the connection (and the transaction) of this context

    DbCommand Command(string sql, object?[] parameters)
    {
        var connection = Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            Database.OpenConnection();
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = Database.CurrentTransaction?.GetDbTransaction();
        if (parameters.Length % 2 != 0)
            throw new ArgumentException("Os parâmetros vão aos pares (nome, valor).");
        for (var i = 0; i < parameters.Length; i += 2)
        {
            var p = command.CreateParameter();
            p.ParameterName = "$" + parameters[i];
            p.Value = parameters[i + 1] switch
            {
                null => DBNull.Value,
                bool b => b ? 1 : 0,
                var v => v,
            };
            command.Parameters.Add(p);
        }
        return command;
    }

    /// <summary>Runs a statement; parameters go in pairs (name, value), named $name in the SQL.</summary>
    public int Execute(string sql, params object?[] parameters)
    {
        using var command = Command(sql, parameters);
        return command.ExecuteNonQuery();
    }

    /// <summary>The first column of the first row, as text, or null.</summary>
    public string? Scalar(string sql, params object?[] parameters)
    {
        using var command = Command(sql, parameters);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Each row read by <paramref name="read"/>.</summary>
    public List<T> Rows<T>(string sql, Func<DbDataReader, T> read, params object?[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(read(reader));
        return rows;
    }

    public string GetMeta(string key, string fallback = "") =>
        Scalar("SELECT value FROM meta WHERE key = $key", "key", key) ?? fallback;

    public void SetMeta(string key, string value) =>
        Execute("INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value",
            "key", key, "value", value);

    public void DeleteMeta(string key) => Execute("DELETE FROM meta WHERE key = $key", "key", key);

    /// <summary>The next number of a counter of this computer kept in meta (inside the transaction of the caller).</summary>
    public int NextSequence(string key)
    {
        var next = int.TryParse(GetMeta(key, "0"), out var n) ? n + 1 : 1;
        SetMeta(key, next.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return next;
    }

    /// <summary>Runs <paramref name="work"/> in one transaction: all of it or nothing.</summary>
    public T InTransaction<T>(Func<T> work)
    {
        using var tx = Database.BeginTransaction();
        var result = work();
        tx.Commit();
        return result;
    }

    public void InTransaction(Action work) => InTransaction(() =>
    {
        work();
        return 0;
    });
}

/// <summary>For dotnet ef (the migrations): a database in the temporary folder.</summary>
sealed class DesignTimeFactory : IDesignTimeDbContextFactory<LocalDb>
{
    public LocalDb CreateDbContext(string[] args) => new(Path.Combine(Path.GetTempPath(), "decisao-design.db"));
}

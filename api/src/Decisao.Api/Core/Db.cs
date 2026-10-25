using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage;

namespace Decisao.Api.Core;

/// <summary>
/// The database, shared by every company: the rows of a company carry its tenant_id and
/// are isolated by the query filters here; raw SQL compares tenant_id itself.
///
/// SaveChanges stamps ids, the company and the audit columns, and keeps the history of
/// the audited records (AuditRecord, the Envers revisions of the Java API): one revision
/// per transaction, each record with its snapshot, children included.
/// </summary>
public partial class AppDb(DbContextOptions<AppDb> options, Tenant tenant) : DbContext(options)
{
    public Tenant Tenant { get; } = tenant;

    // Read by the query filters, per context instance
    public string TenantId => Tenant.Id;

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<AuditRevision>(e =>
        {
            e.ToTable("audit_revision");
            e.Property(r => r.Id).UseIdentityAlwaysColumn();
            e.Property(r => r.TenantId).HasMaxLength(14);
            e.HasIndex(r => r.UserId);
        });
        model.Entity<AuditRecord>(e =>
        {
            e.ToTable("audit_record");
            e.HasKey(r => new { r.RevisionId, r.EntityType, r.EntityId });
            e.Property(r => r.TenantId).HasMaxLength(14);
            e.Property(r => r.EntityType).HasMaxLength(100);
            e.Property(r => r.Data).HasColumnType("jsonb");
            e.HasOne(r => r.Revision).WithMany().HasForeignKey(r => r.RevisionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => new { r.TenantId, r.EntityType, r.EntityId, r.RevisionId });
            e.HasIndex(r => new { r.TenantId, r.EntityType, r.RevType });
        });
        model.Entity<DocumentSequence>(e =>
        {
            e.ToTable("document_sequence");
            e.HasKey(s => new { s.TenantId, s.Key });
            e.Property(s => s.Key).HasMaxLength(50);
            e.Property(s => s.Prefix).HasMaxLength(10);
        });

        Schema.Configure(model);
        JsonbProperties(model);
        Conventions(model);
        Checks.Configure(model);
    }

    // jsonb values are scalars: their types (the installments of a term) are never entities
    private static void JsonbProperties(ModelBuilder model)
    {
        var entities = model.Model.GetEntityTypes().Where(e => !e.IsOwned()).Select(e => e.ClrType).Distinct().ToList();
        var properties = entities.SelectMany(clr => clr.GetProperties()
            .Where(p => p.GetCustomAttribute<JsonbAttribute>() is not null).Select(p => (clr, p))).ToList();
        foreach (var (_, property) in properties)
        {
            var type = property.PropertyType;
            var element = type.IsGenericType ? type.GetGenericArguments().Last() : type;
            if (element.IsClass && element != typeof(string) && model.Model.FindEntityType(element) is not null)
            {
                model.Ignore(element);
            }
        }
        foreach (var (clr, property) in properties)
        {
            model.Entity(clr).Property(property.PropertyType, property.Name).HasColumnType("jsonb");
        }
    }

    // snake_case names, ids generated here, decimals and jsonb, and the filter of the company
    private void Conventions(ModelBuilder model)
    {
        foreach (var entity in model.Model.GetEntityTypes().ToList())
        {
            if (entity.ClrType is { } clr && !entity.HasSharedClrType && entity.GetTableName() == clr.Name)
            {
                entity.SetTableName(Snake(clr.Name));
            }
            var table = entity.GetTableName()!;
            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(Snake(property.Name));
                var member = property.PropertyInfo;
                if (member?.GetCustomAttribute<JsonbAttribute>() is not null)
                {
                    Jsonb(property);
                }
                else if (member is not null)
                {
                    // The rules of the API are the columns too: @Size(max) the length, @NotNull not null
                    if (property.ClrType == typeof(string) && property.GetMaxLength() is null
                            && member.GetCustomAttribute<SizeAttribute>() is { Max: < int.MaxValue } size)
                    {
                        property.SetMaxLength(size.Max);
                    }
                    // and the other strings the varchar(255) of Hibernate
                    if (property.ClrType == typeof(string) && property.GetMaxLength() is null && property.GetColumnType() is null
                            && !property.IsKey())
                    {
                        property.SetMaxLength(255);
                    }
                    if (member.GetCustomAttribute<NotNullAttribute>() is not null || member.GetCustomAttribute<NotBlankAttribute>() is not null)
                    {
                        property.IsNullable = false;
                    }
                }
                if (property.ClrType == typeof(string) && property.Name == nameof(ITenantEntity.TenantId))
                {
                    property.SetMaxLength(14);
                    property.IsNullable = entity.ClrType != typeof(AuditRevision) && entity.ClrType != typeof(AuditRecord)
                        ? false : property.IsNullable;
                }
            }
            var key = entity.FindPrimaryKey();
            if (key is not null)
            {
                key.SetName("pk_" + table);
                foreach (var property in key.Properties.Where(p => p.ClrType == typeof(Guid)))
                {
                    property.ValueGenerated = ValueGenerated.Never;
                }
            }
            foreach (var foreignKey in entity.GetForeignKeys())
            {
                foreignKey.SetConstraintName($"fk_{table}_{string.Join("_", foreignKey.Properties.Select(p => Snake(p.Name)))}");
            }
            foreach (var index in entity.GetIndexes())
            {
                index.SetDatabaseName((index.IsUnique ? "uq_" : "ix_") + table + "_"
                    + string.Join("_", index.Properties.Select(p => Snake(p.Name))));
            }
            if (typeof(ITenantEntity).IsAssignableFrom(entity.ClrType) && entity.BaseType is null)
            {
                GetType().GetMethod(nameof(FilterByTenant), BindingFlags.NonPublic | BindingFlags.Instance)!
                    .MakeGenericMethod(entity.ClrType).Invoke(this, [model]);
            }
        }
    }

    private void FilterByTenant<T>(ModelBuilder model) where T : class, ITenantEntity
    {
        model.Entity<T>().HasQueryFilter(e => e.TenantId == TenantId);
    }

    private static void Jsonb(IMutableProperty property)
    {
        var type = property.ClrType;
        var converter = typeof(JsonbConverter<>).MakeGenericType(type);
        property.SetValueConverter((Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter)Activator.CreateInstance(converter)!);
        property.SetValueComparer((ValueComparer)Activator.CreateInstance(typeof(JsonbComparer<>).MakeGenericType(type))!);
        property.SetColumnType("jsonb");
    }

    // PartnerAddress -> partner_address, cityIbgeCode -> city_ibge_code
    public static string Snake(string name)
    {
        var text = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                if (i > 0 && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1])
                        || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1]))))
                {
                    text.Append('_');
                }
                text.Append(char.ToLowerInvariant(c));
            }
            else
            {
                text.Append(c);
            }
        }
        return text.ToString();
    }

    public string TableOf<T>() => Model.FindEntityType(typeof(T))!.GetTableName()!;

    // ---- saving

    private IDbContextTransaction? revisionTransaction;
    private AuditRevision? revision;
    private readonly Dictionary<(string, Guid), AuditRecord> records = [];

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        Prepare().GetAwaiter().GetResult();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await Prepare();
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private async Task Prepare()
    {
        ChangeTracker.DetectChanges();
        var now = Clock.Now();
        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Metadata.FindPrimaryKey() is { Properties: [{ ClrType: var keyType } key] } && keyType == typeof(Guid)
                        && entry.Property(key.Name).CurrentValue is Guid id && id == Guid.Empty)
                {
                    entry.Property(key.Name).CurrentValue = Ids.New();
                }
                if (entry.Metadata.FindProperty(nameof(ITenantEntity.TenantId)) is { } tenantProperty
                        && entry.Entity is not AuditRevision and not AuditRecord
                        && string.IsNullOrEmpty(entry.Property(tenantProperty.Name).CurrentValue as string))
                {
                    if (Tenant.CompanyId is null)
                    {
                        throw new InvalidOperationException($"{entry.Metadata.DisplayName()} written without a company");
                    }
                    entry.Property(tenantProperty.Name).CurrentValue = Tenant.CompanyId;
                }
                if (entry.Entity is IStamped stamped)
                {
                    stamped.CreatedAt ??= now;
                    stamped.CreatedBy ??= Tenant.Actor;
                    stamped.UpdatedAt = now;
                    stamped.UpdatedBy = Tenant.Actor;
                }
            }
            else if (entry.State == EntityState.Modified && entry.Entity is IStamped stamped)
            {
                stamped.UpdatedAt = now;
                stamped.UpdatedBy = Tenant.Actor;
            }
        }
        if (Auditing)
        {
            await Audit(now);
        }
    }

    // Off for the rows of the system (the seed of a company), which Envers never saw either
    public bool Auditing { get; set; } = true;

    // Envers rev types
    public const short Create = 0, Modify = 1, Delete = 2;
    private const short Unchanged = -1;

    private static short KindOf(EntityEntry entry) => entry.State switch
    {
        EntityState.Added => Create,
        EntityState.Deleted => Delete,
        _ => Modify,
    };

    private async Task Audit(DateTimeOffset now)
    {
        var roots = new Dictionary<object, short>(ReferenceEqualityComparer.Instance);
        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            if (entry.State is EntityState.Unchanged or EntityState.Detached || entry.Entity is AuditRecord or AuditRevision)
            {
                continue;
            }
            if (entry.Entity is IAudited and TenantModel)
            {
                if (entry.State == EntityState.Modified && !AuditedChange(entry))
                {
                    roots.TryAdd(entry.Entity, Unchanged);
                    continue;
                }
                roots[entry.Entity] = KindOf(entry);
                continue;
            }
            var root = await RootOf(entry);
            if (root is not null && (!roots.TryGetValue(root, out var kind) || kind == Unchanged))
            {
                roots[root] = KindOf(Entry(root));
            }
        }
        var changed = roots.Where(each => each.Value >= 0).ToList();
        if (changed.Count == 0)
        {
            return;
        }
        var transaction = Database.CurrentTransaction;
        if (revision is null || transaction is null || !ReferenceEquals(transaction, revisionTransaction))
        {
            revision = new AuditRevision
            {
                TenantId = Tenant.CompanyId,
                Timestamp = now.ToUnixTimeMilliseconds(),
                UserId = Tenant.Actor,
            };
            Add(revision);
            revisionTransaction = transaction;
            records.Clear();
        }
        foreach (var (root, type) in changed)
        {
            var entry = Entry(root);
            foreach (var collection in entry.Collections)
            {
                // The inverse of a one-way many-to-many (membership → stores) has no member to load
                if (collection.Metadata.PropertyInfo is null && collection.Metadata.FieldInfo is null)
                {
                    continue;
                }
                if (!collection.IsLoaded && entry.State != EntityState.Added)
                {
                    await collection.LoadAsync();
                }
            }
            var model = (TenantModel)root;
            var key = (root.GetType().Name, model.Id);
            var data = JsonSerializer.Serialize(root, root.GetType(), Json.Snapshot);
            if (records.TryGetValue(key, out var record))
            {
                record.Data = data;
                record.RevType = record.RevType == Create && type != Delete ? Create : type;
                continue;
            }
            record = new AuditRecord
            {
                Revision = revision,
                TenantId = Tenant.CompanyId,
                EntityType = key.Item1,
                EntityId = model.Id,
                RevType = type,
                Data = data,
            };
            records[key] = record;
            Add(record);
        }
    }

    // A change of fields kept in the history (not only updatedAt, the last login...)
    private static bool AuditedChange(EntityEntry entry) => entry.Properties.Any(p => p.IsModified
        && p.Metadata.PropertyInfo?.GetCustomAttribute<NotAuditedAttribute>() is null
        && p.Metadata.PropertyInfo is not null);

    /// <summary>
    /// The audited record a row belongs to: the principal whose collection holds it (the
    /// order of an item), or whose many-to-many it joins (the membership of a role)
    /// </summary>
    private async Task<object?> RootOf(EntityEntry entry)
    {
        foreach (var foreignKey in entry.Metadata.GetForeignKeys())
        {
            var principal = foreignKey.PrincipalEntityType;
            var owned = foreignKey.PrincipalToDependent is { IsCollection: true }
                || principal.GetSkipNavigations().Any(s => s.ForeignKey == foreignKey);
            if (!owned)
            {
                continue;
            }
            var values = foreignKey.Properties.Select(p => entry.State == EntityState.Deleted
                ? entry.OriginalValues[p] : entry.CurrentValues[p]).ToArray();
            if (values.Any(v => v is null))
            {
                continue;
            }
            var found = ChangeTracker.Entries()
                .FirstOrDefault(e => e.Metadata == principal
                    && principal.FindPrimaryKey()!.Properties.Select(p => e.CurrentValues[p]).SequenceEqual(values))
                ?.Entity ?? await FindAsync(principal.ClrType, values);
            if (found is null)
            {
                continue;
            }
            return found is IAudited and TenantModel ? found : await RootOf(Entry(found));
        }
        return null;
    }

    // ---- reads

    /// <summary>Locks the row until the commit (SELECT ... FOR UPDATE)</summary>
    public async Task<bool> Lock<T>(Guid id) where T : class
    {
        // The table name comes from the model, never from the request
#pragma warning disable EF1002
        var rows = typeof(ITenantEntity).IsAssignableFrom(typeof(T))
            ? await Database.SqlQueryRaw<Guid>($"select id as \"Value\" from {TableOf<T>()} where id = {{0}} and tenant_id = {{1}} for update",
                id, TenantId).ToListAsync()
            : await Database.SqlQueryRaw<Guid>($"select id as \"Value\" from {TableOf<T>()} where id = {{0}} for update", id).ToListAsync();
#pragma warning restore EF1002
        return rows.Count > 0;
    }

    /// <summary>The next number of a kind of document, locked until the commit (02 §10)</summary>
    public async Task<(long Number, string Code)> NextNumber(string key)
    {
        var rows = await Database.SqlQueryRaw<SequenceRow>(
            "update document_sequence set next_value = next_value + 1 where tenant_id = {0} and key = {1}"
            + " returning next_value - 1 as \"Number\", prefix as \"Prefix\", padding as \"Padding\"", TenantId, key).ToListAsync();
        if (rows.Count == 0)
        {
            throw new InvalidOperationException("No document sequence " + key);
        }
        var row = rows[0];
        var digits = row.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return (row.Number, row.Prefix + new string('0', Math.Max(0, row.Padding - digits.Length)) + digits);
    }

    private sealed record SequenceRow(long Number, string Prefix, short Padding);
}

/// <summary>A transaction of the Java API (Envers): who and when</summary>
public sealed class AuditRevision
{
    public long Id { get; set; }
    public string? TenantId { get; set; }
    public long Timestamp { get; set; }
    public Guid? UserId { get; set; }
}

/// <summary>A record as it was after a revision: rev type 0 create, 1 update, 2 delete</summary>
public sealed class AuditRecord
{
    public long RevisionId { get; set; }
    public AuditRevision? Revision { get; set; }
    public string? TenantId { get; set; }
    public required string EntityType { get; set; }
    public Guid EntityId { get; set; }
    public short RevType { get; set; }
    public required string Data { get; set; }
}

/// <summary>Numbering of a kind of document in the company (02 §10); derived, not audited</summary>
public sealed class DocumentSequence : ITenantEntity
{
    public string TenantId { get; set; } = "";
    public required string Key { get; set; }
    public required string Prefix { get; set; }
    public short Padding { get; set; }
    public long NextValue { get; set; }
}

public sealed class JsonbConverter<T>() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<T, string>(
    value => JsonSerializer.Serialize(value, Json.Snapshot),
    text => JsonSerializer.Deserialize<T>(text, Json.Snapshot)!);

public sealed class JsonbComparer<T>() : ValueComparer<T>(
    (a, b) => JsonSerializer.Serialize(a, Json.Snapshot) == JsonSerializer.Serialize(b, Json.Snapshot),
    value => value == null ? 0 : JsonSerializer.Serialize(value, Json.Snapshot).GetHashCode(),
    value => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json.Snapshot), Json.Snapshot)!);

public static class ModelBuilders
{
    /// <summary>The children of a record (its items): kept, answered and audited with it</summary>
    public static void Children<T, TChild>(this EntityTypeBuilder<T> entity, Expression<Func<T, IEnumerable<TChild>?>> items,
        string foreignKey) where T : class where TChild : class
    {
        entity.HasMany(items).WithOne().HasForeignKey(foreignKey).IsRequired().OnDelete(DeleteBehavior.Cascade);
        entity.Navigation(items!).AutoInclude();
    }

    /// <summary>A unique constraint of the company: tenant_id comes first</summary>
    public static IndexBuilder<T> UniqueInTenant<T>(this EntityTypeBuilder<T> entity, params string[] columns) where T : class =>
        entity.HasIndex([nameof(ITenantEntity.TenantId), .. columns]).IsUnique();

    /// <summary>A reference to another record, without a navigation (the FK of a uuid column)</summary>
    public static void References<T, TOther>(this EntityTypeBuilder<T> entity, string property,
        DeleteBehavior delete = DeleteBehavior.Restrict) where T : class where TOther : class
    {
        entity.HasOne<TOther>().WithMany().HasForeignKey(property).OnDelete(delete);
    }
}

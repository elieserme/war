using Decisao.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Infrastructure;

internal sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    /// <summary>Maps the tenant root and its identity constraints.</summary>
    public void Configure(EntityTypeBuilder<Tenant> b)
    {
        b.ToTable("tenant", "saas");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(150);
    }
}

internal sealed class CompanyConfiguration : IEntityTypeConfiguration<Company>
{
    /// <summary>Maps companies within the tenant boundary.</summary>
    public void Configure(EntityTypeBuilder<Company> b)
    {
        b.ToTable("company", "organization", t => t.HasCheckConstraint(
            "ck_company_document", "document ~ '^([0-9]{11}|[A-Z0-9]{12}[0-9]{2})$'"));
        b.HasKey(x => new { x.TenantId, x.Id });
        b.Property(x => x.TenantId).HasColumnName("tenant_id");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Document).HasColumnName("document").HasMaxLength(14);
        b.Property(x => x.LegalName).HasColumnName("legal_name").HasMaxLength(200);
        b.HasIndex(x => x.Document).IsUnique();
        b.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class StoreConfiguration : IEntityTypeConfiguration<Store>
{
    /// <summary>Maps establishments and their owning company.</summary>
    public void Configure(EntityTypeBuilder<Store> b)
    {
        b.ToTable("store", "organization");
        b.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
        b.Property(x => x.TenantId).HasColumnName("tenant_id");
        b.Property(x => x.CompanyId).HasColumnName("company_id");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(150);
        b.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    /// <summary>Maps warehouses to their establishment.</summary>
    public void Configure(EntityTypeBuilder<Warehouse> b)
    {
        b.ToTable("warehouse", "inventory");
        b.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
        b.Property(x => x.TenantId).HasColumnName("tenant_id");
        b.Property(x => x.CompanyId).HasColumnName("company_id");
        b.Property(x => x.StoreId).HasColumnName("store_id");
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.Name).HasColumnName("name").HasMaxLength(150);
        b.HasOne<Store>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class RevisionConfiguration : IEntityTypeConfiguration<Revision>
{
    /// <summary>Maps the revision record used to order synchronized changes.</summary>
    public void Configure(EntityTypeBuilder<Revision> b)
    {
        b.ToTable("revision", "audit");
        b.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
        b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        b.Property(x => x.TenantId).HasColumnName("tenant_id");
        b.Property(x => x.CompanyId).HasColumnName("company_id");
        b.Property(x => x.ActorId).HasColumnName("actor_id");
        b.Property(x => x.CorrelationId).HasColumnName("correlation_id");
        b.Property(x => x.CreatedAt).HasColumnName("created_at");
        b.Property(x => x.Changes).HasColumnName("changes").HasColumnType("jsonb");
        b.HasIndex(x => new { x.TenantId, x.CompanyId, x.CreatedAt });
    }
}

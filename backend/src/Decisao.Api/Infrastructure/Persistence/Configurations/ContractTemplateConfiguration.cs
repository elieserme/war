// Mirrors api/db/migrations/20261203120000_contract_templates.sql

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class ContractTemplateConfiguration : IEntityTypeConfiguration<ContractTemplate>
{
    public void Configure(EntityTypeBuilder<ContractTemplate> builder)
    {
        builder.ToTable("contract_template", t =>
        {
            t.HasCheckConstraint("ck_contract_template_kind", "kind in ('sale', 'service_order')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Kind).HasMaxLength(20);
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.Body).HasMaxLength(50000);
        builder.HasIndex(e => new { e.TenantId, e.Kind }).IsUnique().HasDatabaseName("uq_contract_template_kind");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_contract_template_tenant_id");
    }
}

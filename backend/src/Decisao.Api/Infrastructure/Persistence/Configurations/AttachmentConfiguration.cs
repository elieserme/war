// Mirrors api/db/migrations/20261120193920_service_order_attachments.sql

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class AttachmentConfiguration : IEntityTypeConfiguration<Attachment>
{
    public void Configure(EntityTypeBuilder<Attachment> builder)
    {
        builder.ToTable("attachment", t => t.HasCheckConstraint("ck_attachment_kind", "kind in ('document', 'photo', 'other')"));
        builder.HasKey(e => new { e.TenantId, e.Id }).HasName("pk_attachment");
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.EntityType).HasMaxLength(40);
        builder.Property(e => e.Kind).HasMaxLength(20).HasDefaultValue("document");
        builder.Property(e => e.Path).HasMaxLength(500);
        builder.Property(e => e.ThumbPath).HasMaxLength(500);
        builder.Property(e => e.FileName).HasMaxLength(255);
        builder.Property(e => e.MimeType).HasMaxLength(100);
        builder.Property(e => e.ChecksumSha256).HasMaxLength(64);
        builder.Property(e => e.Description).HasMaxLength(255);
        builder.HasIndex(e => new { e.TenantId, e.EntityType, e.EntityId }).HasDatabaseName("ix_attachment_entity");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_attachment_tenant_id");
    }
}

using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Attachment(ModelBuilder model)
    {
        var table = model.Entity("attachment");
        table.ToTable("attachment");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("entity_type").HasColumnType("character varying(40)").IsRequired();
        table.Property<Guid>("entity_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("kind").HasColumnType("character varying(20)").IsRequired().HasDefaultValueSql("'document'");
        table.Property<string>("path").HasColumnType("character varying(500)").IsRequired();
        table.Property<string?>("thumb_path").HasColumnType("character varying(500)");
        table.Property<string>("file_name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("mime_type").HasColumnType("character varying(100)").IsRequired();
        table.Property<int>("size_bytes").HasColumnType("integer").IsRequired();
        table.Property<string>("checksum_sha256").HasColumnType("character varying(64)").IsRequired();
        table.Property<string?>("description").HasColumnType("character varying(255)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_attachment");
        table.ToTable(t => t.HasCheckConstraint("ck_attachment_kind", "(kind in ('document', 'photo', 'other'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "entity_type", "entity_id" }, "ix_attachment_entity");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_attachment_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_attachment_tenant_company");
    }
}

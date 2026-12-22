using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void SupportAttachment(ModelBuilder model)
    {
        var table = model.Entity("support_attachment");
        table.ToTable("support_attachment");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("message_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("file_name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("content_type").HasColumnType("character varying(100)").IsRequired();
        table.Property<int>("size_bytes").HasColumnType("integer").IsRequired();
        table.Property<string>("storage_key").HasColumnType("character varying(500)").IsRequired();
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_support_attachment");
        table.HasIndex(new[] { "message_id" }, "ix_support_attachment_message_id");
        table.HasIndex(new[] { "tenant_id", "message_id" }, "ix_support_attachment_scope");
    }
}

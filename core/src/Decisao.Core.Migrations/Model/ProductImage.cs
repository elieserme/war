using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void ProductImage(ModelBuilder model)
    {
        var table = model.Entity("product_image");
        table.ToTable("product_image");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("product_id").HasColumnType("uuid").IsRequired();
        table.Property<string?>("path").HasColumnType("character varying(500)");
        table.Property<string?>("alt_text").HasColumnType("character varying(255)");
        table.Property<int>("sort_order").HasColumnType("integer").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("tenant_id", "id").HasName("pk_product_image");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "tenant_id", "product_id" }, "ix_product_image_product_id");
    }
}

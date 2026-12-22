using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void CostCenter(ModelBuilder model)
    {
        var table = model.Entity("cost_center");
        table.ToTable("cost_center");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string?>("code").HasColumnType("character varying(50)");
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<bool>("active").HasColumnType("boolean").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("tenant_id", "id").HasName("pk_cost_center");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
    }
}

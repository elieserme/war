using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void ContractTemplate(ModelBuilder model)
    {
        var table = model.Entity("contract_template");
        table.ToTable("contract_template");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("kind").HasColumnType("character varying(20)").IsRequired();
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("body").HasColumnType("character varying(50000)").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("tenant_id", "id").HasName("pk_contract_template");
        table.ToTable(t => t.HasCheckConstraint("ck_contract_template_kind", "(kind in ('sale', 'service_order'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "tenant_id", "kind" }, "uq_contract_template_kind").IsUnique().HasFilter("deleted_at IS NULL");
    }
}

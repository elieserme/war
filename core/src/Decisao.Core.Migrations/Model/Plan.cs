using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Plan(ModelBuilder model)
    {
        var table = model.Entity("plan");
        table.ToTable("plan");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("code").HasColumnType("character varying(50)").IsRequired();
        table.Property<string>("name").HasColumnType("character varying(100)").IsRequired();
        table.Property<string?>("description").HasColumnType("character varying(500)");
        table.Property<decimal>("price").HasColumnType("numeric(12,2)").IsRequired();
        table.Property<int?>("max_users").HasColumnType("integer");
        table.Property<int?>("max_stores").HasColumnType("integer");
        table.Property<bool>("active").HasColumnType("boolean").IsRequired();
        table.Property<bool>("public").HasColumnType("boolean").IsRequired();
        table.Property<bool>("is_default").HasColumnType("boolean").IsRequired();
        table.Property<int>("sort_order").HasColumnType("integer").IsRequired();
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.HasKey("id").HasName("pk_plan");
        table.ToTable(t => t.HasCheckConstraint("ck_plan_default", "((NOT is_default) OR (active AND public))"));
        table.ToTable(t => t.HasCheckConstraint("ck_plan_max_stores", "((max_stores IS NULL) OR (max_stores >= 1))"));
        table.ToTable(t => t.HasCheckConstraint("ck_plan_max_users", "((max_users IS NULL) OR (max_users >= 1))"));
        table.ToTable(t => t.HasCheckConstraint("ck_plan_price", "(price >= (0)::numeric)"));
        table.Property<int?>("max_fiscal_documents").HasColumnType("integer");
        table.ToTable(t => t.HasCheckConstraint("ck_plan_max_fiscal_documents", "((max_fiscal_documents IS NULL) OR (max_fiscal_documents >= 1))"));
        table.HasIndex(new[] { "code" }, "uq_plan_code").IsUnique();
        table.HasIndex(new[] { "is_default" }, "uq_plan_default").IsUnique().HasFilter("is_default");
    }
}

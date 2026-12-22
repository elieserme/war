using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void ServiceOrderQuestion(ModelBuilder model)
    {
        var table = model.Entity("service_order_question");
        table.ToTable("service_order_question");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("question").HasColumnType("character varying(500)").IsRequired();
        table.Property<string>("answer_type").HasColumnType("character varying(10)").IsRequired().HasDefaultValueSql("'text'");
        table.Property<string[]>("options").HasColumnType("text[]").IsRequired().HasDefaultValueSql("('{}')");
        table.Property<bool>("required").HasColumnType("boolean").IsRequired().HasDefaultValueSql("FALSE");
        table.Property<short>("position").HasColumnType("smallint").IsRequired().HasDefaultValueSql("0");
        table.Property<bool>("active").HasColumnType("boolean").IsRequired().HasDefaultValueSql("TRUE");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_service_order_question");
        table.ToTable(t => t.HasCheckConstraint("ck_service_order_question_answer_type", "(answer_type in ('text', 'yes_no', 'choice'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "position" }, "ix_service_order_question_position");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_service_order_question_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_service_order_question_tenant_company");
    }
}

using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void ServiceOrderAnswer(ModelBuilder model)
    {
        var table = model.Entity("service_order_answer");
        table.ToTable("service_order_answer");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("service_order_id").HasColumnType("uuid").IsRequired();
        table.Property<short>("line").HasColumnType("smallint").IsRequired();
        table.Property<Guid>("question_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("question").HasColumnType("character varying(500)").IsRequired();
        table.Property<string>("answer_type").HasColumnType("character varying(10)").IsRequired();
        table.Property<string>("answer").HasColumnType("character varying(2000)").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_service_order_answer");
        table.ToTable(t => t.HasCheckConstraint("ck_service_order_answer_answer_type", "(answer_type in ('text', 'yes_no', 'choice'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "question_id" }, "ix_service_order_answer_question_id");
        table.HasIndex(new[] { "company_uuid", "service_order_id" }, "ix_service_order_answer_service_order_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_service_order_answer_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_service_order_answer_tenant_company");
    }
}

using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FiscalEvent(ModelBuilder model)
    {
        var table = model.Entity("fiscal_event");
        table.ToTable("fiscal_event");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("kind").HasColumnType("character varying(15)").IsRequired();
        table.Property<string>("environment").HasColumnType("character varying(20)").IsRequired();
        table.Property<Guid?>("document_id").HasColumnType("uuid");
        table.Property<short?>("sequence").HasColumnType("smallint");
        table.Property<short?>("series").HasColumnType("smallint");
        table.Property<int?>("number_start").HasColumnType("integer");
        table.Property<int?>("number_end").HasColumnType("integer");
        table.Property<short?>("year").HasColumnType("smallint");
        table.Property<string>("text").HasColumnType("character varying(1000)").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(12)").IsRequired().HasDefaultValueSql("'pending'");
        table.Property<string?>("acbr_id").HasColumnType("character varying(100)");
        table.Property<string?>("protocol").HasColumnType("character varying(60)");
        table.Property<string>("messages").HasColumnType("jsonb").IsRequired().HasDefaultValueSql("('[]')");
        table.Property<string?>("xml_path").HasColumnType("character varying(255)");
        table.Property<string?>("pdf_path").HasColumnType("character varying(255)");
        table.Property<DateTimeOffset?>("next_check_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_fiscal_event");
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_event_correction", "(((kind)::text <> 'correction'::text) OR ((document_id IS NOT NULL) AND (sequence >= 1) AND (sequence <= 20)))"));
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_event_environment", "((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))"));
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_event_inutilization", "(((kind)::text <> 'inutilization'::text) OR ((series IS NOT NULL) AND (year IS NOT NULL) AND (number_start >= 1) AND (number_end >= number_start)))"));
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_event_kind", "((kind)::text = ANY (ARRAY['correction'::text, 'inutilization'::text]))"));
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_event_status", "((status)::text = ANY (ARRAY['pending'::text, 'registered'::text, 'rejected'::text, 'error'::text]))"));
        table.Property<short>("model").HasColumnType("smallint").IsRequired().HasDefaultValueSql("55");
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_event_model", "(model = ANY (ARRAY[55, 65]))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "created_at" }, "ix_fiscal_event_created_at");
        table.HasIndex(new[] { "company_uuid", "document_id", "created_at" }, "ix_fiscal_event_document_id");
        table.HasIndex(new[] { "company_uuid", "kind", "created_at" }, "ix_fiscal_event_kind");
        table.HasIndex(new[] { "next_check_at" }, "ix_fiscal_event_next_check_at").HasFilter("(status)::text = 'pending'::text");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_fiscal_event_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_fiscal_event_tenant_company");
    }
}

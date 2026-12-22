using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FiscalDocument(ModelBuilder model)
    {
        var table = model.Entity("fiscal_document");
        table.ToTable("fiscal_document");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<string>("source_type").HasColumnType("character varying(20)").IsRequired();
        table.Property<Guid>("source_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("source_code").HasColumnType("character varying(30)").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<string>("kind").HasColumnType("character varying(5)").IsRequired();
        table.Property<string>("environment").HasColumnType("character varying(20)").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(12)").IsRequired().HasDefaultValueSql("'pending'");
        table.Property<string?>("acbr_id").HasColumnType("character varying(100)");
        table.Property<string?>("series").HasColumnType("character varying(5)");
        table.Property<string?>("number").HasColumnType("character varying(20)");
        table.Property<string?>("access_key").HasColumnType("character varying(60)");
        table.Property<string?>("verification_code").HasColumnType("character varying(60)");
        table.Property<string?>("link_url").HasColumnType("character varying(1000)");
        table.Property<string?>("customer_name").HasColumnType("character varying(300)");
        table.Property<decimal>("amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<string>("request").HasColumnType("jsonb").IsRequired();
        table.Property<string>("messages").HasColumnType("jsonb").IsRequired().HasDefaultValueSql("('[]')");
        table.Property<DateTimeOffset?>("issued_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("authorized_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("xml_path").HasColumnType("character varying(255)");
        table.Property<string?>("pdf_path").HasColumnType("character varying(255)");
        table.Property<string?>("cancel_reason").HasColumnType("character varying(255)");
        table.Property<DateTimeOffset?>("cancel_requested_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("cancelled_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("next_check_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_fiscal_document");
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_document_environment", "((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))"));
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_document_source_type", "((source_type)::text = ANY (ARRAY['service_order'::text, 'sales_order'::text]))"));
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_document_status", "((status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text, 'denied'::text]))"));
        table.Property<string?>("consult_url").HasColumnType("character varying(255)");
        table.Property<string?>("qr_code").HasColumnType("character varying(1000)");
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_document_kind", "((kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text, 'nfse'::text]))"));
        table.Property<string?>("contingency").HasColumnType("jsonb");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "created_at" }, "ix_fiscal_document_created_at");
        table.HasIndex(new[] { "next_check_at" }, "ix_fiscal_document_next_check_at").HasFilter("(status)::text = ANY (ARRAY['pending'::text, 'cancelling'::text])");
        table.HasIndex(new[] { "company_uuid", "source_type", "source_id", "kind" }, "uq_fiscal_document_source").IsUnique().HasFilter("(status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'cancelling'::text])");
        table.HasIndex(new[] { "company_uuid", "kind", "environment", "series", "number" }, "uq_fiscal_document_number").IsUnique().HasFilter("((kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text])) AND ((status)::text <> ALL (ARRAY['rejected'::text, 'error'::text]))");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_fiscal_document_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_fiscal_document_tenant_company");
    }
}

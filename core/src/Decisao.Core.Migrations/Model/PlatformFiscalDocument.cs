using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PlatformFiscalDocument(ModelBuilder model)
    {
        var table = model.Entity("platform_fiscal_document");
        table.ToTable("platform_fiscal_document");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("company_id").HasColumnType("character varying(14)").IsRequired();
        table.Property<Guid>("invoice_id").HasColumnType("uuid").IsRequired();
        table.Property<long>("invoice_number").HasColumnType("bigint").IsRequired();
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<string>("kind").HasColumnType("character varying(5)").IsRequired().HasDefaultValueSql("'nfse'");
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
        table.HasKey("id").HasName("pk_platform_fiscal_document");
        table.ToTable(t => t.HasCheckConstraint("ck_platform_fiscal_document_environment", "((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))"));
        table.ToTable(t => t.HasCheckConstraint("ck_platform_fiscal_document_kind", "((kind)::text = 'nfse'::text)"));
        table.ToTable(t => t.HasCheckConstraint("ck_platform_fiscal_document_status", "((status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text]))"));
        table.HasIndex(new[] { "company_id", "created_at" }, "ix_platform_fiscal_document_company_id");
        table.HasIndex(new[] { "created_at" }, "ix_platform_fiscal_document_created_at");
        table.HasIndex(new[] { "invoice_id", "created_at" }, "ix_platform_fiscal_document_invoice_id");
        table.HasIndex(new[] { "next_check_at" }, "ix_platform_fiscal_document_next_check_at").HasFilter("(status)::text = ANY (ARRAY['pending'::text, 'cancelling'::text])");
        table.HasIndex(new[] { "invoice_id" }, "uq_platform_fiscal_document_invoice").IsUnique().HasFilter("(status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'cancelling'::text])");
    }
}

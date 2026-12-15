using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215022000_Fiscal : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "service_code",
            table: "service_order_item",
            type: "character varying(10)",
            maxLength: 10,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "max_fiscal_documents",
            table: "plan",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "acbr_token",
            columns: table => new
            {
                id = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)1),
                access_token = table.Column<string>(type: "text", nullable: false),
                expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_acbr_token", x => x.id);
                table.CheckConstraint("ck_acbr_token_single", "id = 1");
            });

        migrationBuilder.CreateTable(
            name: "fiscal_document",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                source_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                source_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                kind = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false),
                environment = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false, defaultValue: "pending"),
                acbr_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                series = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                access_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                verification_code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                link_url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                customer_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                request = table.Column<string>(type: "jsonb", nullable: false),
                messages = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'"),
                issued_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                authorized_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                xml_path = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                pdf_path = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                cancel_reason = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                cancel_requested_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                next_check_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_fiscal_document", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_fiscal_document_environment", "(environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])");
                table.CheckConstraint("ck_fiscal_document_kind", "(kind)::text = ANY (ARRAY['nfe'::text, 'nfse'::text])");
                table.CheckConstraint("ck_fiscal_document_source_type", "(source_type)::text = ANY (ARRAY['service_order'::text, 'sales_order'::text])");
                table.CheckConstraint("ck_fiscal_document_status", "(status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text, 'denied'::text])");
                table.ForeignKey(
                    name: "fk_fiscal_document_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "fiscal_settings",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                nfe_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                nfe_environment = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "homologacao"),
                nfe_series = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)1),
                nfe_next_number_homologacao = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                nfe_next_number_producao = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                nfe_operation_nature = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false, defaultValue: "Venda de mercadoria"),
                nfe_cfop_internal = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false, defaultValue: "5102"),
                nfe_cfop_interstate = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false, defaultValue: "6102"),
                nfe_additional_info = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                nfse_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                nfse_environment = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "homologacao"),
                nfse_provider = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                nfse_city_environments = table.Column<List<string>>(type: "character varying(20)[]", nullable: false, defaultValueSql: "'{}'"),
                nfse_city_credentials = table.Column<List<string>>(type: "character varying(30)[]", nullable: false, defaultValueSql: "'{}'"),
                nfse_national_code = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: true),
                nfse_municipal_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                nfse_iss_rate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                nfse_special_regime = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                nfse_prefecture_sealed = table.Column<string>(type: "text", nullable: true),
                certificate_subject = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                certificate_cnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                certificate_issuer = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                certificate_serial = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                certificate_thumbprint = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                certificate_valid_from = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                certificate_valid_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                certificate_uploaded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                certificate_uploaded_by = table.Column<Guid>(type: "uuid", nullable: true),
                certificate_warned_days = table.Column<short>(type: "smallint", nullable: true),
                acbr_synced_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_fiscal_settings", x => x.tenant_id);
                table.CheckConstraint("ck_fiscal_settings_nfe_environment", "(nfe_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])");
                table.CheckConstraint("ck_fiscal_settings_nfse_environment", "(nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])");
                table.ForeignKey(
                    name: "fk_fiscal_settings_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "platform_fiscal_document",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                invoice_number = table.Column<long>(type: "bigint", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                kind = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: false, defaultValue: "nfse"),
                environment = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false, defaultValue: "pending"),
                acbr_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                series = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                access_key = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                verification_code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                link_url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                customer_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                request = table.Column<string>(type: "jsonb", nullable: false),
                messages = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'"),
                issued_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                authorized_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                xml_path = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                pdf_path = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                cancel_reason = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                cancel_requested_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                next_check_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_platform_fiscal_document", x => x.id);
                table.CheckConstraint("ck_platform_fiscal_document_environment", "(environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])");
                table.CheckConstraint("ck_platform_fiscal_document_kind", "(kind)::text = 'nfse'::text");
                table.CheckConstraint("ck_platform_fiscal_document_status", "(status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text])");
                table.ForeignKey(
                    name: "fk_platform_fiscal_document_invoice_id",
                    column: x => x.invoice_id,
                    principalTable: "invoice",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "platform_fiscal_settings",
            columns: table => new
            {
                id = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)1),
                cnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                legal_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                trade_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                municipal_registration = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                tax_regime = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "simples_nacional"),
                email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                zip_code = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                street = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                number = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                complement = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                district = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                city = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                city_ibge_code = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                state = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                nfse_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                nfse_environment = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "homologacao"),
                nfse_provider = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                nfse_city_environments = table.Column<List<string>>(type: "character varying(20)[]", nullable: false, defaultValueSql: "'{}'"),
                nfse_city_credentials = table.Column<List<string>>(type: "character varying(30)[]", nullable: false, defaultValueSql: "'{}'"),
                nfse_national_code = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: true),
                nfse_municipal_code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                nfse_iss_rate = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                nfse_special_regime = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                nfse_description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                certificate_subject = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                certificate_cnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                certificate_issuer = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                certificate_serial = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                certificate_thumbprint = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                certificate_valid_from = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                certificate_valid_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                certificate_uploaded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                certificate_uploaded_by = table.Column<Guid>(type: "uuid", nullable: true),
                acbr_synced_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_platform_fiscal_settings", x => x.id);
                table.CheckConstraint("ck_platform_fiscal_settings_nfse_environment", "(nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])");
                table.CheckConstraint("ck_platform_fiscal_settings_one", "id = 1");
                table.CheckConstraint("ck_platform_fiscal_settings_tax_regime", "(tax_regime)::text = ANY (ARRAY['mei'::text, 'simples_nacional'::text, 'simples_excesso'::text, 'lucro_presumido'::text, 'lucro_real'::text])");
            });

        migrationBuilder.CreateTable(
            name: "service_order_payment",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                service_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                payment_method_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                installments = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)1),
                received_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: true),
                authorization_code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                card_brand = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                pix_txid = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                first_due_date = table.Column<DateOnly>(type: "date", nullable: true),
                notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_service_order_payment", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_service_order_payment_payment_method_id",
                    columns: x => new { x.tenant_id, x.payment_method_id },
                    principalTable: "payment_method",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_service_order_payment_service_order_id",
                    columns: x => new { x.tenant_id, x.service_order_id },
                    principalTable: "service_order",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_service_order_payment_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "fiscal_event",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: false),
                environment = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: true),
                sequence = table.Column<short>(type: "smallint", nullable: true),
                series = table.Column<short>(type: "smallint", nullable: true),
                number_start = table.Column<int>(type: "integer", nullable: true),
                number_end = table.Column<int>(type: "integer", nullable: true),
                year = table.Column<short>(type: "smallint", nullable: true),
                text = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                status = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false, defaultValue: "pending"),
                acbr_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                protocol = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                messages = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'[]'"),
                xml_path = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                pdf_path = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                next_check_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_fiscal_event", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_fiscal_event_correction", "((kind)::text <> 'correction'::text) OR ((document_id IS NOT NULL) AND (sequence >= 1) AND (sequence <= 20))");
                table.CheckConstraint("ck_fiscal_event_environment", "(environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])");
                table.CheckConstraint("ck_fiscal_event_inutilization", "((kind)::text <> 'inutilization'::text) OR ((series IS NOT NULL) AND (year IS NOT NULL) AND (number_start >= 1) AND (number_end >= number_start))");
                table.CheckConstraint("ck_fiscal_event_kind", "(kind)::text = ANY (ARRAY['correction'::text, 'inutilization'::text])");
                table.CheckConstraint("ck_fiscal_event_status", "(status)::text = ANY (ARRAY['pending'::text, 'registered'::text, 'rejected'::text, 'error'::text])");
                table.ForeignKey(
                    name: "fk_fiscal_event_document_id",
                    columns: x => new { x.tenant_id, x.document_id },
                    principalTable: "fiscal_document",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_fiscal_event_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_plan_max_fiscal_documents",
            table: "plan",
            sql: "(max_fiscal_documents IS NULL) OR (max_fiscal_documents >= 1)");

        migrationBuilder.CreateIndex(
            name: "ix_fiscal_document_created_at",
            table: "fiscal_document",
            columns: new[] { "tenant_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_fiscal_document_next_check_at",
            table: "fiscal_document",
            column: "next_check_at",
            filter: "(status)::text = ANY (ARRAY['pending'::text, 'cancelling'::text])");

        migrationBuilder.CreateIndex(
            name: "uq_fiscal_document_number",
            table: "fiscal_document",
            columns: new[] { "tenant_id", "environment", "series", "number" },
            unique: true,
            filter: "((kind)::text = 'nfe'::text) AND ((status)::text <> ALL (ARRAY['rejected'::text, 'error'::text]))");

        migrationBuilder.CreateIndex(
            name: "uq_fiscal_document_source",
            table: "fiscal_document",
            columns: new[] { "tenant_id", "source_type", "source_id", "kind" },
            unique: true,
            filter: "(status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'cancelling'::text])");

        migrationBuilder.CreateIndex(
            name: "ix_fiscal_event_created_at",
            table: "fiscal_event",
            columns: new[] { "tenant_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_fiscal_event_document_id",
            table: "fiscal_event",
            columns: new[] { "tenant_id", "document_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_fiscal_event_kind",
            table: "fiscal_event",
            columns: new[] { "tenant_id", "kind", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_fiscal_event_next_check_at",
            table: "fiscal_event",
            column: "next_check_at",
            filter: "(status)::text = 'pending'::text");

        migrationBuilder.CreateIndex(
            name: "ix_platform_fiscal_document_company_id",
            table: "platform_fiscal_document",
            columns: new[] { "company_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_platform_fiscal_document_created_at",
            table: "platform_fiscal_document",
            column: "created_at");

        migrationBuilder.CreateIndex(
            name: "ix_platform_fiscal_document_invoice_id",
            table: "platform_fiscal_document",
            columns: new[] { "invoice_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_platform_fiscal_document_next_check_at",
            table: "platform_fiscal_document",
            column: "next_check_at",
            filter: "(status)::text = ANY (ARRAY['pending'::text, 'cancelling'::text])");

        migrationBuilder.CreateIndex(
            name: "uq_platform_fiscal_document_invoice",
            table: "platform_fiscal_document",
            column: "invoice_id",
            unique: true,
            filter: "(status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'cancelling'::text])");

        migrationBuilder.CreateIndex(
            name: "ix_service_order_payment_service_order_id",
            table: "service_order_payment",
            columns: new[] { "tenant_id", "service_order_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_payment_tenant_id_payment_method_id",
            table: "service_order_payment",
            columns: new[] { "tenant_id", "payment_method_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "acbr_token");

        migrationBuilder.DropTable(
            name: "fiscal_event");

        migrationBuilder.DropTable(
            name: "fiscal_settings");

        migrationBuilder.DropTable(
            name: "platform_fiscal_document");

        migrationBuilder.DropTable(
            name: "platform_fiscal_settings");

        migrationBuilder.DropTable(
            name: "service_order_payment");

        migrationBuilder.DropTable(
            name: "fiscal_document");

        migrationBuilder.DropCheckConstraint(
            name: "ck_plan_max_fiscal_documents",
            table: "plan");

        migrationBuilder.DropColumn(
            name: "service_code",
            table: "service_order_item");

        migrationBuilder.DropColumn(
            name: "max_fiscal_documents",
            table: "plan");
    }
}

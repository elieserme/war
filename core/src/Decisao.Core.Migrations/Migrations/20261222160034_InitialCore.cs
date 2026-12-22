using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261222160034_InitialCore : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterDatabase()
            .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,")
            .Annotation("Npgsql:PostgresExtension:unaccent", ",,");

        migrationBuilder.CreateTable(
            name: "acbr_token",
            columns: table => new
            {
                id = table.Column<short>(type: "smallint", nullable: false, defaultValueSql: "1"),
                access_token = table.Column<string>(type: "text", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_acbr_token", x => x.id);
                table.CheckConstraint("ck_acbr_token_single", "(id = 1)");
            });

        migrationBuilder.CreateTable(
            name: "company",
            columns: table => new
            {
                id = table.Column<string>(type: "character varying(14)", nullable: false),
                blocked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                blocked_reason = table.Column<string>(type: "character varying(500)", nullable: true),
                city = table.Column<string>(type: "character varying(255)", nullable: true),
                city_ibge_code = table.Column<string>(type: "character varying(7)", nullable: true),
                cnae = table.Column<string>(type: "character varying(7)", nullable: true),
                complement = table.Column<string>(type: "character varying(255)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                district = table.Column<string>(type: "character varying(255)", nullable: true),
                email = table.Column<string>(type: "character varying(255)", nullable: true),
                inactivity_warned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                inactivity_warnings = table.Column<short>(type: "smallint", nullable: false, defaultValueSql: "0"),
                last_access_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                legal_name = table.Column<string>(type: "character varying(255)", nullable: false),
                logo_path = table.Column<string>(type: "character varying(500)", nullable: true),
                municipal_registration = table.Column<string>(type: "character varying(50)", nullable: true),
                number = table.Column<string>(type: "character varying(255)", nullable: true),
                phone = table.Column<string>(type: "character varying(30)", nullable: true),
                settings = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "('{}')"),
                state = table.Column<string>(type: "character varying(2)", nullable: true),
                state_registration = table.Column<string>(type: "character varying(255)", nullable: true),
                status = table.Column<string>(type: "character varying(20)", nullable: false, defaultValueSql: "'active'"),
                street = table.Column<string>(type: "character varying(255)", nullable: true),
                tax_regime = table.Column<string>(type: "character varying(30)", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                terms_version = table.Column<string>(type: "character varying(20)", nullable: true),
                trade_name = table.Column<string>(type: "character varying(255)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                website = table.Column<string>(type: "character varying(255)", nullable: true),
                zip_code = table.Column<string>(type: "character varying(8)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_company", x => x.id);
                table.UniqueConstraint("AK_company_tenant_id", x => x.tenant_id);
                table.CheckConstraint("ck_company_status", "(status in ('active', 'suspended', 'cancelled'))");
                table.CheckConstraint("ck_company_tax_regime", "(tax_regime in ('mei', 'simples_nacional', 'simples_excesso', 'lucro_presumido', 'lucro_real'))");
            });

        migrationBuilder.CreateTable(
            name: "company_deletion",
            columns: table => new
            {
                company_id = table.Column<string>(type: "character varying(14)", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                files_deleted = table.Column<int>(type: "integer", nullable: false),
                last_access_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                trade_name = table.Column<string>(type: "character varying(255)", nullable: false),
                users_left = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_company_deletion", x => new { x.company_id, x.deleted_at });
            });

        migrationBuilder.CreateTable(
            name: "email_outbox",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                attempts = table.Column<short>(type: "smallint", nullable: false),
                company_id = table.Column<string>(type: "character varying(14)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_error = table.Column<string>(type: "text", nullable: true),
                payload = table.Column<string>(type: "jsonb", nullable: false),
                send_after = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                template = table.Column<string>(type: "character varying(50)", nullable: false),
                to_email = table.Column<string>(type: "character varying(255)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_email_outbox", x => x.id);
                table.CheckConstraint("ck_email_outbox_status", "(status in ('pending', 'sent', 'failed'))");
            });

        migrationBuilder.CreateTable(
            name: "payment_event",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                error = table.Column<string>(type: "text", nullable: true),
                external_id = table.Column<string>(type: "character varying(100)", nullable: false),
                payload = table.Column<string>(type: "jsonb", nullable: false),
                processed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                provider = table.Column<string>(type: "character varying(30)", nullable: false),
                received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                resource_id = table.Column<string>(type: "character varying(100)", nullable: true),
                topic = table.Column<string>(type: "character varying(50)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_payment_event", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "permission",
            columns: table => new
            {
                code = table.Column<string>(type: "character varying(100)", nullable: false),
                description = table.Column<string>(type: "character varying(255)", nullable: false),
                module = table.Column<string>(type: "character varying(50)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_permission", x => x.code);
            });

        migrationBuilder.CreateTable(
            name: "plan",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                code = table.Column<string>(type: "character varying(50)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                description = table.Column<string>(type: "character varying(500)", nullable: true),
                is_default = table.Column<bool>(type: "boolean", nullable: false),
                max_fiscal_documents = table.Column<int>(type: "integer", nullable: true),
                max_stores = table.Column<int>(type: "integer", nullable: true),
                max_users = table.Column<int>(type: "integer", nullable: true),
                name = table.Column<string>(type: "character varying(100)", nullable: false),
                price = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                @public = table.Column<bool>(name: "public", type: "boolean", nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_plan", x => x.id);
                table.CheckConstraint("ck_plan_default", "((NOT is_default) OR (active AND public))");
                table.CheckConstraint("ck_plan_max_fiscal_documents", "((max_fiscal_documents IS NULL) OR (max_fiscal_documents >= 1))");
                table.CheckConstraint("ck_plan_max_stores", "((max_stores IS NULL) OR (max_stores >= 1))");
                table.CheckConstraint("ck_plan_max_users", "((max_users IS NULL) OR (max_users >= 1))");
                table.CheckConstraint("ck_plan_price", "(price >= (0)::numeric)");
            });

        migrationBuilder.CreateTable(
            name: "platform_fiscal_settings",
            columns: table => new
            {
                id = table.Column<short>(type: "smallint", nullable: false, defaultValueSql: "1"),
                acbr_synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                certificate_cnpj = table.Column<string>(type: "character varying(14)", nullable: true),
                certificate_issuer = table.Column<string>(type: "character varying(500)", nullable: true),
                certificate_serial = table.Column<string>(type: "character varying(100)", nullable: true),
                certificate_subject = table.Column<string>(type: "character varying(500)", nullable: true),
                certificate_thumbprint = table.Column<string>(type: "character varying(100)", nullable: true),
                certificate_uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                certificate_uploaded_by = table.Column<Guid>(type: "uuid", nullable: true),
                certificate_valid_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                certificate_valid_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                city = table.Column<string>(type: "character varying(255)", nullable: true),
                city_ibge_code = table.Column<string>(type: "character varying(7)", nullable: true),
                cnpj = table.Column<string>(type: "character varying(14)", nullable: true),
                complement = table.Column<string>(type: "character varying(255)", nullable: true),
                district = table.Column<string>(type: "character varying(255)", nullable: true),
                email = table.Column<string>(type: "character varying(255)", nullable: true),
                legal_name = table.Column<string>(type: "character varying(255)", nullable: true),
                municipal_registration = table.Column<string>(type: "character varying(50)", nullable: true),
                nfse_city_credentials = table.Column<string[]>(type: "character varying(30)[]", nullable: false, defaultValueSql: "('{}')"),
                nfse_city_environments = table.Column<string[]>(type: "character varying(20)[]", nullable: false, defaultValueSql: "('{}')"),
                nfse_description = table.Column<string>(type: "character varying(500)", nullable: true),
                nfse_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "FALSE"),
                nfse_environment = table.Column<string>(type: "character varying(20)", nullable: false, defaultValueSql: "'homologacao'"),
                nfse_iss_rate = table.Column<decimal>(type: "numeric(5,2)", nullable: true),
                nfse_municipal_code = table.Column<string>(type: "character varying(20)", nullable: true),
                nfse_national_code = table.Column<string>(type: "character varying(6)", nullable: true),
                nfse_provider = table.Column<string>(type: "character varying(100)", nullable: true),
                nfse_special_regime = table.Column<short>(type: "smallint", nullable: false, defaultValueSql: "0"),
                number = table.Column<string>(type: "character varying(255)", nullable: true),
                phone = table.Column<string>(type: "character varying(30)", nullable: true),
                state = table.Column<string>(type: "character varying(2)", nullable: true),
                street = table.Column<string>(type: "character varying(255)", nullable: true),
                tax_regime = table.Column<string>(type: "character varying(30)", nullable: false, defaultValueSql: "'simples_nacional'"),
                trade_name = table.Column<string>(type: "character varying(255)", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                zip_code = table.Column<string>(type: "character varying(8)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_platform_fiscal_settings", x => x.id);
                table.CheckConstraint("ck_platform_fiscal_settings_nfse_environment", "((nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))");
                table.CheckConstraint("ck_platform_fiscal_settings_one", "(id = 1)");
                table.CheckConstraint("ck_platform_fiscal_settings_tax_regime", "((tax_regime)::text = ANY (ARRAY['mei'::text, 'simples_nacional'::text, 'simples_excesso'::text, 'lucro_presumido'::text, 'lucro_real'::text]))");
            });

        migrationBuilder.CreateTable(
            name: "platform_partner",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                commission_months = table.Column<int>(type: "integer", nullable: true),
                commission_percent = table.Column<decimal>(type: "numeric(5,2)", nullable: false, defaultValueSql: "0.0"),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                document = table.Column<string>(type: "character varying(14)", nullable: true),
                email = table.Column<string>(type: "character varying(255)", nullable: true),
                kind = table.Column<string>(type: "character varying(20)", nullable: false, defaultValueSql: "'other'"),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                notes = table.Column<string>(type: "character varying(2000)", nullable: true),
                phone = table.Column<string>(type: "character varying(20)", nullable: true),
                pix_key = table.Column<string>(type: "character varying(255)", nullable: true),
                referral_code = table.Column<string>(type: "character varying(30)", nullable: false),
                status = table.Column<string>(type: "character varying(20)", nullable: false, defaultValueSql: "'active'"),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_platform_partner", x => x.id);
                table.CheckConstraint("ck_platform_partner_commission_months", "(commission_months is null or commission_months > 0)");
                table.CheckConstraint("ck_platform_partner_commission_percent", "(commission_percent >= 0 and commission_percent <= 100)");
                table.CheckConstraint("ck_platform_partner_kind", "(kind in ('consultant', 'accountant', 'other'))");
                table.CheckConstraint("ck_platform_partner_status", "(status in ('active', 'inactive'))");
            });

        migrationBuilder.CreateTable(
            name: "attachment",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                checksum_sha256 = table.Column<string>(type: "character varying(64)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                description = table.Column<string>(type: "character varying(255)", nullable: true),
                entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                entity_type = table.Column<string>(type: "character varying(40)", nullable: false),
                file_name = table.Column<string>(type: "character varying(255)", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", nullable: false, defaultValueSql: "'document'"),
                mime_type = table.Column<string>(type: "character varying(100)", nullable: false),
                path = table.Column<string>(type: "character varying(500)", nullable: false),
                size_bytes = table.Column<int>(type: "integer", nullable: false),
                thumb_path = table.Column<string>(type: "character varying(500)", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_attachment", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_attachment_kind", "(kind in ('document', 'photo', 'other'))");
                table.ForeignKey(
                    name: "fk_attachment_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "audit_logs",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuidv7()"),
                action = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                entity_id = table.Column<string>(type: "text", nullable: false),
                entity_name = table.Column<string>(type: "text", nullable: false),
                new_values = table.Column<string>(type: "jsonb", nullable: true),
                old_values = table.Column<string>(type: "jsonb", nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_audit_logs", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_audit_logs_company",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id");
            });

        migrationBuilder.CreateTable(
            name: "audit_revision",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                timestamp = table.Column<long>(type: "bigint", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_audit_revision", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_audit_revision_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "brand",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_brand", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_brand_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "color",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                rgb = table.Column<string>(type: "character varying(9)", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_color", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_color_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "contract_template",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<string>(type: "character varying(50000)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                kind = table.Column<string>(type: "character varying(20)", nullable: false),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contract_template", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_contract_template_kind", "(kind in ('sale', 'service_order'))");
                table.ForeignKey(
                    name: "fk_contract_template_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "cost_center",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                code = table.Column<string>(type: "character varying(50)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_cost_center", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_cost_center_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "custom_user",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                avatar_path = table.Column<string>(type: "character varying(500)", nullable: true),
                blocked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                blocked_reason = table.Column<string>(type: "character varying(500)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                email = table.Column<string>(type: "character varying(255)", nullable: false),
                failed_login_count = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                last_login_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_tenant_id = table.Column<string>(type: "character varying(14)", nullable: true),
                locale = table.Column<string>(type: "character varying(10)", nullable: false, defaultValueSql: "'pt-br'"),
                locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                password_changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                password_hash = table.Column<string>(type: "character varying(255)", nullable: false),
                phone = table.Column<string>(type: "character varying(30)", nullable: true),
                social_login_disabled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                social_login_disabled_by = table.Column<string>(type: "character varying(20)", nullable: true),
                terms_accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                totp_enabled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                totp_last_step = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "0"),
                totp_recovery_codes = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "('{}')"),
                totp_secret = table.Column<string>(type: "character varying(255)", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_custom_user", x => x.id);
                table.CheckConstraint("ck_custom_user_social_login_disabled_by", "(social_login_disabled_by in ('owner', 'platform'))");
                table.ForeignKey(
                    name: "fk_custom_user_last_tenant_id",
                    column: x => x.last_tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "document_sequence",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                key = table.Column<string>(type: "character varying(50)", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                next_value = table.Column<long>(type: "bigint", nullable: false),
                padding = table.Column<short>(type: "smallint", nullable: false),
                prefix = table.Column<string>(type: "character varying(10)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_document_sequence", x => new { x.tenant_id, x.key });
                table.ForeignKey(
                    name: "fk_document_sequence_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "financial_category",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                code = table.Column<string>(type: "character varying(50)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                dre_group = table.Column<string>(type: "character varying(30)", nullable: true),
                is_system = table.Column<bool>(type: "boolean", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", nullable: false),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_financial_category", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_financial_category_dre_group", "(dre_group in ('gross_revenue', 'deductions', 'cogs', 'operating_expenses', 'financial_income', 'financial_expenses', 'other'))");
                table.CheckConstraint("ck_financial_category_kind", "(kind in ('income', 'expense'))");
                table.ForeignKey(
                    name: "fk_financial_category_parent_id",
                    columns: x => new { x.tenant_id, x.parent_id },
                    principalTable: "financial_category",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_category_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "fiscal_document",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                acbr_id = table.Column<string>(type: "character varying(100)", nullable: true),
                access_key = table.Column<string>(type: "character varying(60)", nullable: true),
                amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                authorized_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                cancel_reason = table.Column<string>(type: "character varying(255)", nullable: true),
                cancel_requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                consult_url = table.Column<string>(type: "character varying(255)", nullable: true),
                contingency = table.Column<string>(type: "jsonb", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                customer_name = table.Column<string>(type: "character varying(300)", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                environment = table.Column<string>(type: "character varying(20)", nullable: false),
                issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                kind = table.Column<string>(type: "character varying(5)", nullable: false),
                link_url = table.Column<string>(type: "character varying(1000)", nullable: true),
                messages = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "('[]')"),
                next_check_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                number = table.Column<string>(type: "character varying(20)", nullable: true),
                pdf_path = table.Column<string>(type: "character varying(255)", nullable: true),
                qr_code = table.Column<string>(type: "character varying(1000)", nullable: true),
                request = table.Column<string>(type: "jsonb", nullable: false),
                series = table.Column<string>(type: "character varying(5)", nullable: true),
                source_code = table.Column<string>(type: "character varying(30)", nullable: false),
                source_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_type = table.Column<string>(type: "character varying(20)", nullable: false),
                status = table.Column<string>(type: "character varying(12)", nullable: false, defaultValueSql: "'pending'"),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                verification_code = table.Column<string>(type: "character varying(60)", nullable: true),
                xml_path = table.Column<string>(type: "character varying(255)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_fiscal_document", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_fiscal_document_environment", "((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))");
                table.CheckConstraint("ck_fiscal_document_kind", "((kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text, 'nfse'::text]))");
                table.CheckConstraint("ck_fiscal_document_source_type", "((source_type)::text = ANY (ARRAY['service_order'::text, 'sales_order'::text]))");
                table.CheckConstraint("ck_fiscal_document_status", "((status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text, 'denied'::text]))");
                table.ForeignKey(
                    name: "fk_fiscal_document_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "fiscal_settings",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                acbr_synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                certificate_cnpj = table.Column<string>(type: "character varying(14)", nullable: true),
                certificate_issuer = table.Column<string>(type: "character varying(500)", nullable: true),
                certificate_serial = table.Column<string>(type: "character varying(100)", nullable: true),
                certificate_subject = table.Column<string>(type: "character varying(500)", nullable: true),
                certificate_thumbprint = table.Column<string>(type: "character varying(100)", nullable: true),
                certificate_uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                certificate_uploaded_by = table.Column<Guid>(type: "uuid", nullable: true),
                certificate_valid_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                certificate_valid_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                certificate_warned_days = table.Column<short>(type: "smallint", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                nfce_csc_id = table.Column<int>(type: "integer", nullable: true),
                nfce_csc_sealed = table.Column<string>(type: "text", nullable: true),
                nfce_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "FALSE"),
                nfce_environment = table.Column<string>(type: "character varying(20)", nullable: false, defaultValueSql: "'homologacao'"),
                nfce_next_number_homologacao = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "1"),
                nfce_next_number_producao = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "1"),
                nfce_series = table.Column<short>(type: "smallint", nullable: false, defaultValueSql: "1"),
                nfe_additional_info = table.Column<string>(type: "character varying(2000)", nullable: true),
                nfe_cfop_internal = table.Column<string>(type: "character varying(4)", nullable: false, defaultValueSql: "'5102'"),
                nfe_cfop_interstate = table.Column<string>(type: "character varying(4)", nullable: false, defaultValueSql: "'6102'"),
                nfe_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "FALSE"),
                nfe_environment = table.Column<string>(type: "character varying(20)", nullable: false, defaultValueSql: "'homologacao'"),
                nfe_next_number_homologacao = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "1"),
                nfe_next_number_producao = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "1"),
                nfe_operation_nature = table.Column<string>(type: "character varying(60)", nullable: false, defaultValueSql: "'Venda de mercadoria'"),
                nfe_series = table.Column<short>(type: "smallint", nullable: false, defaultValueSql: "1"),
                nfse_city_credentials = table.Column<string[]>(type: "character varying(30)[]", nullable: false, defaultValueSql: "('{}')"),
                nfse_city_environments = table.Column<string[]>(type: "character varying(20)[]", nullable: false, defaultValueSql: "('{}')"),
                nfse_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "FALSE"),
                nfse_environment = table.Column<string>(type: "character varying(20)", nullable: false, defaultValueSql: "'homologacao'"),
                nfse_iss_rate = table.Column<decimal>(type: "numeric(5,2)", nullable: true),
                nfse_municipal_code = table.Column<string>(type: "character varying(20)", nullable: true),
                nfse_national_code = table.Column<string>(type: "character varying(6)", nullable: true),
                nfse_prefecture_sealed = table.Column<string>(type: "text", nullable: true),
                nfse_provider = table.Column<string>(type: "character varying(100)", nullable: true),
                nfse_special_regime = table.Column<short>(type: "smallint", nullable: false, defaultValueSql: "0"),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_fiscal_settings", x => x.tenant_id);
                table.CheckConstraint("ck_fiscal_settings_nfce_environment", "((nfce_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))");
                table.CheckConstraint("ck_fiscal_settings_nfe_environment", "((nfe_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))");
                table.CheckConstraint("ck_fiscal_settings_nfse_environment", "((nfse_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))");
                table.ForeignKey(
                    name: "fk_fiscal_settings_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "invitation",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                accepted_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                company_id = table.Column<string>(type: "character varying(14)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                email = table.Column<string>(type: "character varying(255)", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                name = table.Column<string>(type: "character varying(255)", nullable: true),
                role_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                store_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                token_hash = table.Column<string>(type: "character varying(64)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_invitation", x => x.id);
                table.CheckConstraint("ck_invitation_status", "(status in ('pending', 'accepted', 'revoked', 'expired'))");
                table.ForeignKey(
                    name: "fk_invitation_company_id",
                    column: x => x.company_id,
                    principalTable: "company",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "nfce_station",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                name = table.Column<string>(type: "character varying(100)", nullable: false),
                seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                series = table.Column<short>(type: "smallint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_nfce_station", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_nfce_station_series", "((series >= 1) AND (series <= 889))");
                table.ForeignKey(
                    name: "fk_nfce_station_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "payment_term",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                installments = table.Column<string>(type: "jsonb", nullable: false),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_payment_term", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_payment_term_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "product_category",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                description = table.Column<string>(type: "character varying(5000)", nullable: true),
                image_path = table.Column<string>(type: "character varying(500)", nullable: true),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                slug = table.Column<string>(type: "character varying(255)", nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_product_category", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_product_category_parent_id",
                    columns: x => new { x.tenant_id, x.parent_id },
                    principalTable: "product_category",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_product_category_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "role",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "character varying(50)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                description = table.Column<string>(type: "character varying(1000)", nullable: true),
                is_system = table.Column<bool>(type: "boolean", nullable: false),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                permission_codes = table.Column<string[]>(type: "text[]", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_role", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_role_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "service_order_question",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "TRUE"),
                answer_type = table.Column<string>(type: "character varying(10)", nullable: false, defaultValueSql: "'text'"),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                options = table.Column<string[]>(type: "text[]", nullable: false, defaultValueSql: "('{}')"),
                position = table.Column<short>(type: "smallint", nullable: false, defaultValueSql: "0"),
                question = table.Column<string>(type: "character varying(500)", nullable: false),
                required = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "FALSE"),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_service_order_question", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_service_order_question_answer_type", "(answer_type in ('text', 'yes_no', 'choice'))");
                table.ForeignKey(
                    name: "fk_service_order_question_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "store",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                city = table.Column<string>(type: "character varying(255)", nullable: true),
                city_ibge_code = table.Column<string>(type: "character varying(7)", nullable: true),
                cnpj = table.Column<string>(type: "character varying(14)", nullable: true),
                complement = table.Column<string>(type: "character varying(255)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                district = table.Column<string>(type: "character varying(255)", nullable: true),
                email = table.Column<string>(type: "character varying(255)", nullable: true),
                image_path = table.Column<string>(type: "character varying(500)", nullable: true),
                is_headquarters = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "FALSE"),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                number = table.Column<string>(type: "character varying(20)", nullable: true),
                opening_hours = table.Column<string>(type: "character varying(500)", nullable: true),
                phone = table.Column<string>(type: "character varying(20)", nullable: true),
                state = table.Column<string>(type: "character varying(2)", nullable: true),
                state_registration = table.Column<string>(type: "character varying(30)", nullable: true),
                street = table.Column<string>(type: "character varying(255)", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                zip_code = table.Column<string>(type: "character varying(8)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_store", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_store_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "unit",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "character varying(10)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                decimals = table.Column<short>(type: "smallint", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                description = table.Column<string>(type: "character varying(255)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_unit", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_unit_decimals", "(decimals between 0 and 4)");
                table.ForeignKey(
                    name: "fk_unit_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "invoice",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                company_id = table.Column<string>(type: "character varying(14)", nullable: false),
                company_name = table.Column<string>(type: "character varying(255)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                credit_applied = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                discount = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                due_soon_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                mp_payment_id = table.Column<string>(type: "character varying(50)", nullable: true),
                note = table.Column<string>(type: "character varying(500)", nullable: true),
                number = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                overdue_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                paid_amount = table.Column<decimal>(type: "numeric(12,2)", nullable: true),
                paid_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                payment_method = table.Column<string>(type: "character varying(30)", nullable: true),
                pending_payment_id = table.Column<string>(type: "character varying(30)", nullable: true),
                period_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                period_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                read_only_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                refunded = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                total = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_invoice", x => x.id);
                table.CheckConstraint("ck_invoice_amounts", "((amount >= (0)::numeric) AND (discount >= (0)::numeric) AND (credit_applied >= (0)::numeric) AND (total >= (0)::numeric) AND (refunded >= (0)::numeric))");
                table.CheckConstraint("ck_invoice_status", "((status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text, ('void'::character varying)::text, ('refunded'::character varying)::text]))");
                table.ForeignKey(
                    name: "fk_invoice_plan_id",
                    column: x => x.plan_id,
                    principalTable: "plan",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "platform_account",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                email = table.Column<string>(type: "character varying(255)", nullable: false),
                failed_login_count = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                last_login_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: true),
                password_hash = table.Column<string>(type: "character varying(255)", nullable: false),
                role = table.Column<string>(type: "character varying(20)", nullable: false),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                totp_enabled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                totp_last_step = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "0"),
                totp_secret = table.Column<string>(type: "character varying(255)", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_platform_account", x => x.id);
                table.CheckConstraint("ck_platform_account_partner", "(((role)::text = 'partner'::text) = (partner_id IS NOT NULL))");
                table.CheckConstraint("ck_platform_account_role", "((role)::text = ANY (ARRAY[('operator'::character varying)::text, ('partner'::character varying)::text]))");
                table.CheckConstraint("ck_platform_account_status", "((status)::text = ANY (ARRAY[('active'::character varying)::text, ('blocked'::character varying)::text]))");
                table.ForeignKey(
                    name: "fk_platform_account_partner_id",
                    column: x => x.partner_id,
                    principalTable: "platform_partner",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "subscription",
            columns: table => new
            {
                company_id = table.Column<string>(type: "character varying(14)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                discount_percent = table.Column<decimal>(type: "numeric(5,2)", nullable: true),
                discount_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_paid_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                next_plan_id = table.Column<Guid>(type: "uuid", nullable: true),
                partner_id = table.Column<Guid>(type: "uuid", nullable: true),
                partner_since = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                period_end = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                period_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                trial_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_subscription", x => x.company_id);
                table.CheckConstraint("ck_subscription_discount", "((discount_percent IS NULL) OR ((discount_percent > (0)::numeric) AND (discount_percent <= (100)::numeric)))");
                table.CheckConstraint("ck_subscription_status", "((status)::text = ANY (ARRAY[('trialing'::character varying)::text, ('active'::character varying)::text, ('past_due'::character varying)::text, ('read_only'::character varying)::text, ('canceled'::character varying)::text]))");
                table.ForeignKey(
                    name: "fk_subscription_company_id",
                    column: x => x.company_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_subscription_next_plan_id",
                    column: x => x.next_plan_id,
                    principalTable: "plan",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_subscription_partner_id",
                    column: x => x.partner_id,
                    principalTable: "platform_partner",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_subscription_plan_id",
                    column: x => x.plan_id,
                    principalTable: "plan",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "audit_record",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision_id = table.Column<long>(type: "bigint", nullable: false),
                entity_type = table.Column<string>(type: "character varying(100)", nullable: false),
                entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                data = table.Column<string>(type: "jsonb", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                rev_type = table.Column<short>(type: "smallint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_audit_record", x => new { x.tenant_id, x.revision_id, x.entity_type, x.entity_id });
                table.CheckConstraint("ck_audit_record_rev_type", "(rev_type in (0, 1, 2))");
                table.ForeignKey(
                    name: "fk_audit_record_revision_id",
                    columns: x => new { x.tenant_id, x.revision_id },
                    principalTable: "audit_revision",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_audit_record_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "brand_model",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                brand_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_brand_model", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_brand_model_brand_id",
                    columns: x => new { x.tenant_id, x.brand_id },
                    principalTable: "brand",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_brand_model_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "password_reset_token",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ip = table.Column<string>(type: "character varying(45)", nullable: true),
                token_hash = table.Column<string>(type: "character varying(64)", nullable: false),
                used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_password_reset_token", x => x.id);
                table.ForeignKey(
                    name: "fk_password_reset_token_user_id",
                    column: x => x.user_id,
                    principalTable: "custom_user",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "refresh_token",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<string>(type: "character varying(14)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                family_id = table.Column<Guid>(type: "uuid", nullable: false),
                ip = table.Column<string>(type: "character varying(45)", nullable: true),
                replaced_by = table.Column<Guid>(type: "uuid", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                token_hash = table.Column<string>(type: "character varying(64)", nullable: false),
                user_agent = table.Column<string>(type: "character varying(500)", nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_refresh_token", x => x.id);
                table.ForeignKey(
                    name: "fk_refresh_token_company_id",
                    column: x => x.company_id,
                    principalTable: "company",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_refresh_token_user_id",
                    column: x => x.user_id,
                    principalTable: "custom_user",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "sync_device",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                app_version = table.Column<string>(type: "character varying(30)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                name = table.Column<string>(type: "character varying(100)", nullable: true),
                number = table.Column<int>(type: "integer", nullable: false),
                pending = table.Column<int>(type: "integer", nullable: false, defaultValueSql: "0"),
                platform = table.Column<string>(type: "character varying(10)", nullable: false),
                push_token = table.Column<string>(type: "character varying(255)", nullable: true),
                pushed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_sync_device", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_sync_device_pending", "(pending >= 0)");
                table.CheckConstraint("ck_sync_device_platform", "(platform in ('ios', 'android', 'windows'))");
                table.ForeignKey(
                    name: "fk_sync_device_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_sync_device_user_id",
                    column: x => x.user_id,
                    principalTable: "custom_user",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "user_company",
            columns: table => new
            {
                membership_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<string>(type: "character varying(14)", nullable: false),
                roles = table.Column<string[]>(type: "text[]", nullable: false),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_company", x => x.membership_id);
                table.ForeignKey(
                    name: "fk_user_company_company_id",
                    column: x => x.company_id,
                    principalTable: "company",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_user_company_user_id",
                    column: x => x.user_id,
                    principalTable: "custom_user",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "user_identity",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                email = table.Column<string>(type: "character varying(255)", nullable: true),
                last_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                provider = table.Column<string>(type: "character varying(20)", nullable: false),
                subject = table.Column<string>(type: "character varying(255)", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_identity", x => x.id);
                table.CheckConstraint("ck_user_identity_provider", "(provider in ('google', 'apple'))");
                table.ForeignKey(
                    name: "fk_user_identity_user_id",
                    column: x => x.user_id,
                    principalTable: "custom_user",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "fiscal_event",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                acbr_id = table.Column<string>(type: "character varying(100)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                document_id = table.Column<Guid>(type: "uuid", nullable: true),
                environment = table.Column<string>(type: "character varying(20)", nullable: false),
                kind = table.Column<string>(type: "character varying(15)", nullable: false),
                messages = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "('[]')"),
                model = table.Column<short>(type: "smallint", nullable: false, defaultValueSql: "55"),
                next_check_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                number_end = table.Column<int>(type: "integer", nullable: true),
                number_start = table.Column<int>(type: "integer", nullable: true),
                pdf_path = table.Column<string>(type: "character varying(255)", nullable: true),
                protocol = table.Column<string>(type: "character varying(60)", nullable: true),
                sequence = table.Column<short>(type: "smallint", nullable: true),
                series = table.Column<short>(type: "smallint", nullable: true),
                status = table.Column<string>(type: "character varying(12)", nullable: false, defaultValueSql: "'pending'"),
                text = table.Column<string>(type: "character varying(1000)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                xml_path = table.Column<string>(type: "character varying(255)", nullable: true),
                year = table.Column<short>(type: "smallint", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_fiscal_event", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_fiscal_event_correction", "(((kind)::text <> 'correction'::text) OR ((document_id IS NOT NULL) AND (sequence >= 1) AND (sequence <= 20)))");
                table.CheckConstraint("ck_fiscal_event_environment", "((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))");
                table.CheckConstraint("ck_fiscal_event_inutilization", "(((kind)::text <> 'inutilization'::text) OR ((series IS NOT NULL) AND (year IS NOT NULL) AND (number_start >= 1) AND (number_end >= number_start)))");
                table.CheckConstraint("ck_fiscal_event_kind", "((kind)::text = ANY (ARRAY['correction'::text, 'inutilization'::text]))");
                table.CheckConstraint("ck_fiscal_event_model", "(model = ANY (ARRAY[55, 65]))");
                table.CheckConstraint("ck_fiscal_event_status", "((status)::text = ANY (ARRAY['pending'::text, 'registered'::text, 'rejected'::text, 'error'::text]))");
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
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "partner",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                birth_date = table.Column<DateOnly>(type: "date", nullable: true),
                code = table.Column<string>(type: "character varying(50)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                credit_limit = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                default_payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                document = table.Column<string>(type: "character varying(14)", nullable: true),
                email = table.Column<string>(type: "character varying(255)", nullable: true),
                ie_indicator = table.Column<string>(type: "character varying(20)", nullable: false),
                is_customer = table.Column<bool>(type: "boolean", nullable: false),
                is_supplier = table.Column<bool>(type: "boolean", nullable: false),
                mobile = table.Column<string>(type: "character varying(20)", nullable: true),
                municipal_registration = table.Column<string>(type: "character varying(30)", nullable: true),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                person_type = table.Column<string>(type: "character varying(20)", nullable: false),
                phone = table.Column<string>(type: "character varying(20)", nullable: true),
                state_registration = table.Column<string>(type: "character varying(30)", nullable: true),
                tags = table.Column<string[]>(type: "text[]", nullable: false),
                trade_name = table.Column<string>(type: "character varying(255)", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                whatsapp = table.Column<string>(type: "character varying(20)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_partner_customer_or_supplier", "(is_customer or is_supplier)");
                table.CheckConstraint("ck_partner_ie_indicator", "(ie_indicator in ('contributor', 'exempt', 'non_contributor'))");
                table.CheckConstraint("ck_partner_person_type", "(person_type in ('individual', 'company'))");
                table.ForeignKey(
                    name: "fk_partner_default_payment_term_id",
                    columns: x => new { x.tenant_id, x.default_payment_term_id },
                    principalTable: "payment_term",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_partner_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "financial_account",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_number = table.Column<string>(type: "character varying(30)", nullable: true),
                active = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "true"),
                agency = table.Column<string>(type: "character varying(20)", nullable: true),
                bank_code = table.Column<string>(type: "character varying(3)", nullable: true),
                bank_name = table.Column<string>(type: "character varying(255)", nullable: true),
                color = table.Column<string>(type: "character varying(7)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                current_balance = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                kind = table.Column<string>(type: "character varying(30)", nullable: false),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                opening_balance = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                opening_date = table.Column<DateOnly>(type: "date", nullable: false),
                pix_key = table.Column<string>(type: "character varying(255)", nullable: true),
                store_id = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_financial_account", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_financial_account_kind", "(kind in ('cash', 'checking', 'savings', 'digital_wallet', 'card_receivables', 'investment'))");
                table.ForeignKey(
                    name: "fk_financial_account_store_id",
                    columns: x => new { x.tenant_id, x.store_id },
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_account_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "membership",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                commission_percent = table.Column<decimal>(type: "numeric(7,4)", nullable: false, defaultValueSql: "0"),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                default_store_id = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                is_owner = table.Column<bool>(type: "boolean", nullable: false),
                job_title = table.Column<string>(type: "character varying(255)", nullable: true),
                joined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_membership", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_membership_status", "(status in ('active', 'suspended'))");
                table.ForeignKey(
                    name: "fk_membership_default_store_id",
                    columns: x => new { x.tenant_id, x.default_store_id },
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_membership_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "warehouse",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                allow_sale = table.Column<bool>(type: "boolean", nullable: false),
                code = table.Column<string>(type: "character varying(20)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                is_default = table.Column<bool>(type: "boolean", nullable: false),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_warehouse", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_warehouse_store_id",
                    columns: x => new { x.tenant_id, x.store_id },
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_warehouse_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "product",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                allow_fraction = table.Column<bool>(type: "boolean", nullable: false),
                average_cost = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                barcode = table.Column<string>(type: "character varying(14)", nullable: true),
                brand_id = table.Column<Guid>(type: "uuid", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: true),
                cest = table.Column<string>(type: "character varying(7)", nullable: true),
                cfop_default = table.Column<string>(type: "character varying(4)", nullable: true),
                controls_stock = table.Column<bool>(type: "boolean", nullable: false),
                cost_price = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                cst_csosn = table.Column<string>(type: "character varying(4)", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                depth_cm = table.Column<decimal>(type: "numeric(10,2)", nullable: true),
                description = table.Column<string>(type: "character varying(5000)", nullable: true),
                height_cm = table.Column<decimal>(type: "numeric(10,2)", nullable: true),
                image_path = table.Column<string>(type: "character varying(500)", nullable: true),
                kind = table.Column<string>(type: "character varying(20)", nullable: false),
                location = table.Column<string>(type: "character varying(100)", nullable: true),
                markup_percent = table.Column<decimal>(type: "numeric(7,4)", nullable: true),
                max_stock = table.Column<decimal>(type: "numeric(15,4)", nullable: true),
                min_stock = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                ncm = table.Column<string>(type: "character varying(8)", nullable: true),
                origin = table.Column<short>(type: "smallint", nullable: false),
                promo_ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                promo_price = table.Column<decimal>(type: "numeric(15,2)", nullable: true),
                promo_starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                sale_price = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                service_code = table.Column<string>(type: "character varying(10)", nullable: true),
                sku = table.Column<string>(type: "character varying(60)", nullable: false),
                tags = table.Column<string[]>(type: "text[]", nullable: false),
                tracking = table.Column<string>(type: "character varying(10)", nullable: false, defaultValueSql: "'none'"),
                unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                warranty_days = table.Column<int>(type: "integer", nullable: true),
                weight_kg = table.Column<decimal>(type: "numeric(15,4)", nullable: true),
                width_cm = table.Column<decimal>(type: "numeric(10,2)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_product", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_product_kind", "(kind in ('product', 'service'))");
                table.CheckConstraint("ck_product_origin", "(origin between 0 and 8)");
                table.CheckConstraint("ck_product_tracking", "(tracking in ('none', 'serial', 'lot'))");
                table.CheckConstraint("ck_product_warranty_days", "(warranty_days >= 0)");
                table.ForeignKey(
                    name: "fk_product_brand_id",
                    columns: x => new { x.tenant_id, x.brand_id },
                    principalTable: "brand",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_product_category_id",
                    columns: x => new { x.tenant_id, x.category_id },
                    principalTable: "product_category",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_product_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_product_unit_id",
                    columns: x => new { x.tenant_id, x.unit_id },
                    principalTable: "unit",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "platform_fiscal_document",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                acbr_id = table.Column<string>(type: "character varying(100)", nullable: true),
                access_key = table.Column<string>(type: "character varying(60)", nullable: true),
                amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                authorized_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                cancel_reason = table.Column<string>(type: "character varying(255)", nullable: true),
                cancel_requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                company_id = table.Column<string>(type: "character varying(14)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                customer_name = table.Column<string>(type: "character varying(300)", nullable: true),
                environment = table.Column<string>(type: "character varying(20)", nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                invoice_number = table.Column<long>(type: "bigint", nullable: false),
                issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                kind = table.Column<string>(type: "character varying(5)", nullable: false, defaultValueSql: "'nfse'"),
                link_url = table.Column<string>(type: "character varying(1000)", nullable: true),
                messages = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "('[]')"),
                next_check_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                number = table.Column<string>(type: "character varying(20)", nullable: true),
                pdf_path = table.Column<string>(type: "character varying(255)", nullable: true),
                request = table.Column<string>(type: "jsonb", nullable: false),
                series = table.Column<string>(type: "character varying(5)", nullable: true),
                status = table.Column<string>(type: "character varying(12)", nullable: false, defaultValueSql: "'pending'"),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                verification_code = table.Column<string>(type: "character varying(60)", nullable: true),
                xml_path = table.Column<string>(type: "character varying(255)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_platform_fiscal_document", x => x.id);
                table.CheckConstraint("ck_platform_fiscal_document_environment", "((environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text]))");
                table.CheckConstraint("ck_platform_fiscal_document_kind", "((kind)::text = 'nfse'::text)");
                table.CheckConstraint("ck_platform_fiscal_document_status", "((status)::text = ANY (ARRAY['pending'::text, 'authorized'::text, 'rejected'::text, 'error'::text, 'cancelling'::text, 'cancelled'::text]))");
                table.ForeignKey(
                    name: "fk_platform_fiscal_document_invoice_id",
                    column: x => x.invoice_id,
                    principalTable: "invoice",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "company_credit",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                amount = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                company_id = table.Column<string>(type: "character varying(14)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                reason = table.Column<string>(type: "character varying(500)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_company_credit", x => x.id);
                table.CheckConstraint("ck_company_credit_amount", "(amount <> (0)::numeric)");
                table.ForeignKey(
                    name: "fk_company_credit_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_company_credit_company_id",
                    column: x => x.company_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_company_credit_invoice_id",
                    column: x => x.invoice_id,
                    principalTable: "invoice",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "contact_message",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                closed_by = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                email = table.Column<string>(type: "character varying(255)", nullable: false),
                ip = table.Column<string>(type: "character varying(45)", nullable: true),
                last_activity_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                locale = table.Column<string>(type: "character varying(10)", nullable: false, defaultValueSql: "'pt-br'"),
                message = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                number = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                phone = table.Column<string>(type: "character varying(40)", nullable: true),
                replied_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "character varying(20)", nullable: false, defaultValueSql: "'open'"),
                subject = table.Column<string>(type: "character varying(200)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contact_message", x => x.id);
                table.CheckConstraint("ck_contact_message_locale", "(locale in ('pt-br', 'en', 'es'))");
                table.CheckConstraint("ck_contact_message_status", "(status in ('open', 'replied', 'closed'))");
                table.ForeignKey(
                    name: "fk_contact_message_closed_by",
                    column: x => x.closed_by,
                    principalTable: "platform_account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "invoice_refund",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                amount = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                mp_refund_id = table.Column<string>(type: "character varying(50)", nullable: true),
                reason = table.Column<string>(type: "character varying(500)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_invoice_refund", x => x.id);
                table.CheckConstraint("ck_invoice_refund_amount", "(amount > (0)::numeric)");
                table.ForeignKey(
                    name: "fk_invoice_refund_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_invoice_refund_invoice_id",
                    column: x => x.invoice_id,
                    principalTable: "invoice",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "partner_payout",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                amount = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                method = table.Column<string>(type: "character varying(30)", nullable: false),
                paid_at = table.Column<DateOnly>(type: "date", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                reference = table.Column<string>(type: "character varying(255)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_payout", x => x.id);
                table.CheckConstraint("ck_partner_payout_amount", "(amount > 0)");
                table.ForeignKey(
                    name: "fk_partner_payout_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_partner_payout_partner_id",
                    column: x => x.partner_id,
                    principalTable: "platform_partner",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "platform_audit",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                action = table.Column<string>(type: "character varying(100)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                data = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                ip = table.Column<string>(type: "character varying(45)", nullable: true),
                target_id = table.Column<string>(type: "character varying(100)", nullable: true),
                target_type = table.Column<string>(type: "character varying(50)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_platform_audit", x => x.id);
                table.ForeignKey(
                    name: "fk_platform_audit_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "platform_session",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                family_id = table.Column<Guid>(type: "uuid", nullable: false),
                ip = table.Column<string>(type: "character varying(45)", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                token_hash = table.Column<string>(type: "character varying(64)", nullable: false),
                user_agent = table.Column<string>(type: "character varying(500)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_platform_session", x => x.id);
                table.ForeignKey(
                    name: "fk_platform_session_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "support_ticket",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                category = table.Column<string>(type: "character varying(20)", nullable: false),
                closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                closed_by = table.Column<Guid>(type: "uuid", nullable: true),
                company_id = table.Column<string>(type: "character varying(14)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_message_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                number = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                opened_by = table.Column<string>(type: "character varying(10)", nullable: false),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                subject = table.Column<string>(type: "character varying(200)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                user_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_support_ticket", x => x.id);
                table.CheckConstraint("ck_support_ticket_category", "(category in ('question', 'problem', 'billing', 'suggestion'))");
                table.CheckConstraint("ck_support_ticket_opened_by", "(opened_by in ('user', 'operator'))");
                table.CheckConstraint("ck_support_ticket_status", "(status in ('waiting_support', 'waiting_user', 'closed'))");
                table.ForeignKey(
                    name: "fk_support_ticket_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_support_ticket_closed_by",
                    column: x => x.closed_by,
                    principalTable: "platform_account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_support_ticket_company_id",
                    column: x => x.company_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_support_ticket_user_id",
                    column: x => x.user_id,
                    principalTable: "custom_user",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "financial_title",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                cancel_reason = table.Column<string>(type: "character varying(1000)", nullable: true),
                cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "character varying(30)", nullable: false),
                competence_date = table.Column<DateOnly>(type: "date", nullable: false),
                cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                description = table.Column<string>(type: "character varying(255)", nullable: false),
                document_number = table.Column<string>(type: "character varying(60)", nullable: true),
                issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                kind = table.Column<string>(type: "character varying(10)", nullable: false),
                notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                number = table.Column<long>(type: "bigint", nullable: false),
                paid_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: true),
                recurrence = table.Column<string>(type: "jsonb", nullable: true),
                source_id = table.Column<Guid>(type: "uuid", nullable: true),
                source_type = table.Column<string>(type: "character varying(20)", nullable: false),
                status = table.Column<string>(type: "character varying(10)", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: true),
                total_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_financial_title", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_financial_title_kind", "(kind in ('receivable', 'payable'))");
                table.CheckConstraint("ck_financial_title_status", "(status in ('open', 'partial', 'paid', 'cancelled'))");
                table.ForeignKey(
                    name: "fk_financial_title_category_id",
                    columns: x => new { x.tenant_id, x.category_id },
                    principalTable: "financial_category",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_title_cost_center_id",
                    columns: x => new { x.tenant_id, x.cost_center_id },
                    principalTable: "cost_center",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_title_partner_id",
                    columns: x => new { x.tenant_id, x.partner_id },
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_title_store_id",
                    columns: x => new { x.tenant_id, x.store_id },
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_title_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "partner_address",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                city = table.Column<string>(type: "character varying(255)", nullable: false),
                city_ibge_code = table.Column<string>(type: "character varying(7)", nullable: true),
                complement = table.Column<string>(type: "character varying(255)", nullable: true),
                country = table.Column<string>(type: "character varying(2)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                district = table.Column<string>(type: "character varying(255)", nullable: true),
                is_default = table.Column<bool>(type: "boolean", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", nullable: false),
                number = table.Column<string>(type: "character varying(20)", nullable: true),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                state = table.Column<string>(type: "character varying(2)", nullable: false),
                street = table.Column<string>(type: "character varying(255)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                zip_code = table.Column<string>(type: "character varying(8)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_address", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_partner_address_kind", "(kind in ('main', 'billing', 'shipping', 'other'))");
                table.ForeignKey(
                    name: "fk_partner_address_partner_id",
                    columns: x => new { x.tenant_id, x.partner_id },
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_partner_address_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "partner_contact",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                email = table.Column<string>(type: "character varying(255)", nullable: true),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                phone = table.Column<string>(type: "character varying(20)", nullable: true),
                role = table.Column<string>(type: "character varying(255)", nullable: true),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_contact", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_partner_contact_partner_id",
                    columns: x => new { x.tenant_id, x.partner_id },
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_partner_contact_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "cash_session",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                closing_amount_declared = table.Column<decimal>(type: "numeric(15,2)", nullable: true),
                closing_amount_expected = table.Column<decimal>(type: "numeric(15,2)", nullable: true),
                closing_summary = table.Column<string>(type: "jsonb", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                difference = table.Column<decimal>(type: "numeric(15,2)", nullable: true),
                financial_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                late_cash = table.Column<decimal>(type: "numeric(15,2)", nullable: false, defaultValueSql: "0.0"),
                notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                opening_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                operator_id = table.Column<Guid>(type: "uuid", nullable: false),
                status = table.Column<string>(type: "character varying(10)", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_cash_session", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_cash_session_status", "(status in ('open', 'closed'))");
                table.ForeignKey(
                    name: "fk_cash_session_financial_account_id",
                    columns: x => new { x.tenant_id, x.financial_account_id },
                    principalTable: "financial_account",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_cash_session_store_id",
                    columns: x => new { x.tenant_id, x.store_id },
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_cash_session_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "financial_transfer",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                description = table.Column<string>(type: "character varying(255)", nullable: true),
                from_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                to_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                transfer_date = table.Column<DateOnly>(type: "date", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_financial_transfer", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_financial_transfer_accounts", "(from_account_id <> to_account_id)");
                table.ForeignKey(
                    name: "fk_financial_transfer_from_account_id",
                    columns: x => new { x.tenant_id, x.from_account_id },
                    principalTable: "financial_account",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_transfer_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_financial_transfer_to_account_id",
                    columns: x => new { x.tenant_id, x.to_account_id },
                    principalTable: "financial_account",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "payment_method",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                allows_change = table.Column<bool>(type: "boolean", nullable: false),
                available_in_pos = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                days_to_settle = table.Column<int>(type: "integer", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                fee_percent = table.Column<decimal>(type: "numeric(7,4)", nullable: false),
                financial_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                generates_receivable = table.Column<bool>(type: "boolean", nullable: false),
                kind = table.Column<string>(type: "character varying(30)", nullable: false),
                max_installments = table.Column<short>(type: "smallint", nullable: false),
                name = table.Column<string>(type: "character varying(255)", nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_payment_method", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_payment_method_kind", "(kind in ('cash', 'pix', 'debit_card', 'credit_card', 'bank_slip', 'bank_transfer', 'store_credit', 'voucher', 'other'))");
                table.ForeignKey(
                    name: "fk_payment_method_financial_account_id",
                    columns: x => new { x.tenant_id, x.financial_account_id },
                    principalTable: "financial_account",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_payment_method_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "membership_role",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                membership_id = table.Column<Guid>(type: "uuid", nullable: false),
                role_id = table.Column<Guid>(type: "uuid", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_membership_role", x => new { x.tenant_id, x.membership_id, x.role_id });
                table.ForeignKey(
                    name: "fk_membership_role_membership_id",
                    columns: x => new { x.tenant_id, x.membership_id },
                    principalTable: "membership",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_membership_role_role_id",
                    columns: x => new { x.tenant_id, x.role_id },
                    principalTable: "role",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_membership_role_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "membership_store",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                membership_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_membership_store", x => new { x.tenant_id, x.membership_id, x.store_id });
                table.ForeignKey(
                    name: "fk_membership_store_membership_id",
                    columns: x => new { x.tenant_id, x.membership_id },
                    principalTable: "membership",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_membership_store_store_id",
                    columns: x => new { x.tenant_id, x.store_id },
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_membership_store_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "inventory_count",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                category_id = table.Column<Guid>(type: "uuid", nullable: true),
                closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                code = table.Column<string>(type: "character varying(20)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                number = table.Column<long>(type: "bigint", nullable: false),
                scope = table.Column<string>(type: "character varying(20)", nullable: false),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_inventory_count", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_inventory_count_scope", "(scope in ('full', 'category', 'selected'))");
                table.CheckConstraint("ck_inventory_count_status", "(status in ('open', 'counting', 'closed', 'cancelled'))");
                table.ForeignKey(
                    name: "fk_inventory_count_category_id",
                    columns: x => new { x.tenant_id, x.category_id },
                    principalTable: "product_category",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_inventory_count_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_inventory_count_warehouse_id",
                    columns: x => new { x.tenant_id, x.warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "purchase_order",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                cancel_reason = table.Column<string>(type: "character varying(1000)", nullable: true),
                cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                code = table.Column<string>(type: "character varying(30)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                discount_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                expected_date = table.Column<DateOnly>(type: "date", nullable: true),
                freight_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                internal_notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                number = table.Column<long>(type: "bigint", nullable: false),
                other_costs = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                subtotal = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                total = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_purchase_order", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_purchase_order_status", "(status in ('draft', 'sent', 'partially_received', 'received', 'cancelled'))");
                table.ForeignKey(
                    name: "fk_purchase_order_payment_term_id",
                    columns: x => new { x.tenant_id, x.payment_term_id },
                    principalTable: "payment_term",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_purchase_order_store_id",
                    columns: x => new { x.tenant_id, x.store_id },
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_purchase_order_supplier_id",
                    columns: x => new { x.tenant_id, x.supplier_id },
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_purchase_order_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_purchase_order_warehouse_id",
                    columns: x => new { x.tenant_id, x.warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "stock_transfer",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "character varying(20)", nullable: false),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                from_warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                number = table.Column<long>(type: "bigint", nullable: false),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                to_warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock_transfer", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_stock_transfer_status", "(status in ('draft', 'completed', 'cancelled'))");
                table.ForeignKey(
                    name: "fk_stock_transfer_from_warehouse_id",
                    columns: x => new { x.tenant_id, x.from_warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_transfer_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_stock_transfer_to_warehouse_id",
                    columns: x => new { x.tenant_id, x.to_warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "product_image",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                alt_text = table.Column<string>(type: "character varying(255)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                path = table.Column<string>(type: "character varying(500)", nullable: true),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_product_image", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_product_image_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_product_image_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "stock_balance",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                average_cost = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_movement_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                reserved_quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock_balance", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_stock_balance_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_balance_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_stock_balance_warehouse_id",
                    columns: x => new { x.tenant_id, x.warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "stock_lot",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "character varying(60)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                expiration_date = table.Column<DateOnly>(type: "date", nullable: true),
                kind = table.Column<string>(type: "character varying(10)", nullable: false),
                manufacturing_date = table.Column<DateOnly>(type: "date", nullable: true),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock_lot", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_stock_lot_kind", "(kind in ('serial', 'lot'))");
                table.ForeignKey(
                    name: "fk_stock_lot_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_lot_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "stock_movement",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                average_cost_after = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                balance_after = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                direction = table.Column<string>(type: "character varying(3)", nullable: false),
                notes = table.Column<string>(type: "text", nullable: true),
                occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                reason = table.Column<string>(type: "character varying(30)", nullable: false),
                reversal_of = table.Column<Guid>(type: "uuid", nullable: true),
                source_id = table.Column<Guid>(type: "uuid", nullable: true),
                source_type = table.Column<string>(type: "character varying(30)", nullable: true),
                total_cost = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                unit_cost = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock_movement", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_stock_movement_direction", "(direction in ('in', 'out'))");
                table.CheckConstraint("ck_stock_movement_reason", "(reason in ( 'initial', 'purchase', 'sale', 'sale_return', 'service_order', 'service_order_return', 'adjustment', 'transfer_in', 'transfer_out', 'inventory', 'loss', 'internal_use', 'reversal'))");
                table.ForeignKey(
                    name: "fk_stock_movement_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_movement_reversal_of",
                    columns: x => new { x.tenant_id, x.reversal_of },
                    principalTable: "stock_movement",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_movement_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_stock_movement_warehouse_id",
                    columns: x => new { x.tenant_id, x.warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "contact_reply",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                author_name = table.Column<string>(type: "character varying(255)", nullable: false),
                body = table.Column<string>(type: "text", nullable: false),
                contact_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contact_reply", x => x.id);
                table.ForeignKey(
                    name: "fk_contact_reply_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_contact_reply_contact_id",
                    column: x => x.contact_id,
                    principalTable: "contact_message",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "partner_commission",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(12,2)", nullable: false),
                @base = table.Column<decimal>(name: "base", type: "numeric(12,2)", nullable: false),
                company_id = table.Column<string>(type: "character varying(14)", nullable: false),
                company_name = table.Column<string>(type: "character varying(255)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                payout_id = table.Column<Guid>(type: "uuid", nullable: true),
                percent = table.Column<decimal>(type: "numeric(5,2)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_commission", x => x.id);
                table.CheckConstraint("ck_partner_commission_amount", "(amount <> 0)");
                table.ForeignKey(
                    name: "fk_partner_commission_invoice_id",
                    column: x => x.invoice_id,
                    principalTable: "invoice",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_partner_commission_partner_id",
                    column: x => x.partner_id,
                    principalTable: "platform_partner",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_partner_commission_payout_id",
                    column: x => x.payout_id,
                    principalTable: "partner_payout",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "support_message",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                author = table.Column<string>(type: "character varying(10)", nullable: false),
                author_name = table.Column<string>(type: "character varying(255)", nullable: false),
                body = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ticket_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_support_message", x => x.id);
                table.CheckConstraint("ck_support_message_author", "(author in ('user', 'operator'))");
                table.ForeignKey(
                    name: "fk_support_message_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_support_message_ticket_id",
                    column: x => x.ticket_id,
                    principalTable: "support_ticket",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_support_message_user_id",
                    column: x => x.user_id,
                    principalTable: "custom_user",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "sales_order",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                approved_discount_by = table.Column<Guid>(type: "uuid", nullable: true),
                cancel_reason = table.Column<string>(type: "character varying(1000)", nullable: true),
                cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                cash_session_id = table.Column<Guid>(type: "uuid", nullable: true),
                change_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                channel = table.Column<string>(type: "character varying(10)", nullable: false),
                code = table.Column<string>(type: "character varying(30)", nullable: false),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                customer_document = table.Column<string>(type: "character varying(14)", nullable: true),
                customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                customer_name = table.Column<string>(type: "character varying(255)", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                delivery_date = table.Column<DateOnly>(type: "date", nullable: true),
                discount_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                discount_percent = table.Column<decimal>(type: "numeric(7,4)", nullable: false),
                freight_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                general_discount_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                internal_notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                late_entry = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "FALSE"),
                notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                number = table.Column<long>(type: "bigint", nullable: false),
                offline_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                other_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                paid_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                seller_id = table.Column<Guid>(type: "uuid", nullable: true),
                service_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                shipping_address = table.Column<string>(type: "jsonb", nullable: true),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                stock_review = table.Column<bool>(type: "boolean", nullable: false, defaultValueSql: "FALSE"),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                subtotal = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                total = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                total_cost = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_sales_order", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_sales_order_channel", "(channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field', 'desktop'))");
                table.CheckConstraint("ck_sales_order_status", "(status in ('draft', 'quote', 'confirmed', 'completed', 'cancelled', 'expired'))");
                table.ForeignKey(
                    name: "fk_sales_order_cash_session_id",
                    columns: x => new { x.tenant_id, x.cash_session_id },
                    principalTable: "cash_session",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_sales_order_customer_id",
                    columns: x => new { x.tenant_id, x.customer_id },
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_sales_order_payment_term_id",
                    columns: x => new { x.tenant_id, x.payment_term_id },
                    principalTable: "payment_term",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_sales_order_store_id",
                    columns: x => new { x.tenant_id, x.store_id },
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_sales_order_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_sales_order_warehouse_id",
                    columns: x => new { x.tenant_id, x.warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "financial_installment",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                bar_code = table.Column<string>(type: "character varying(100)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                discount_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                fee_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                fine_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                installment_number = table.Column<short>(type: "smallint", nullable: false),
                installments_count = table.Column<short>(type: "smallint", nullable: false),
                interest_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                paid_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                paid_at = table.Column<DateOnly>(type: "date", nullable: true),
                payment_method_id = table.Column<Guid>(type: "uuid", nullable: true),
                pix_copy_paste = table.Column<string>(type: "character varying(1000)", nullable: true),
                status = table.Column<string>(type: "character varying(10)", nullable: false),
                title_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_financial_installment", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_financial_installment_status", "(status in ('open', 'partial', 'paid', 'cancelled'))");
                table.ForeignKey(
                    name: "fk_financial_installment_payment_method_id",
                    columns: x => new { x.tenant_id, x.payment_method_id },
                    principalTable: "payment_method",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_installment_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_financial_installment_title_id",
                    columns: x => new { x.tenant_id, x.title_id },
                    principalTable: "financial_title",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "inventory_count_item",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                counted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                counted_by = table.Column<Guid>(type: "uuid", nullable: true),
                counted_quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                expected_quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: true),
                inventory_count_id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_inventory_count_item", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_inventory_count_item_inventory_count_id",
                    columns: x => new { x.tenant_id, x.inventory_count_id },
                    principalTable: "inventory_count",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_inventory_count_item_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_inventory_count_item_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "purchase_order_item",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                description = table.Column<string>(type: "character varying(255)", nullable: false),
                discount_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                line = table.Column<short>(type: "smallint", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                purchase_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                received_quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                supplier_sku = table.Column<string>(type: "character varying(60)", nullable: true),
                total = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                unit_cost = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_purchase_order_item", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_purchase_order_item_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_purchase_order_item_purchase_order_id",
                    columns: x => new { x.tenant_id, x.purchase_order_id },
                    principalTable: "purchase_order",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_purchase_order_item_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "purchase_receipt",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "character varying(30)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                discount_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                financial_category_id = table.Column<Guid>(type: "uuid", nullable: true),
                freight_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                generate_payable = table.Column<bool>(type: "boolean", nullable: false),
                invoice_date = table.Column<DateOnly>(type: "date", nullable: true),
                invoice_key = table.Column<string>(type: "character varying(44)", nullable: true),
                invoice_number = table.Column<string>(type: "character varying(20)", nullable: true),
                invoice_series = table.Column<string>(type: "character varying(5)", nullable: true),
                notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                number = table.Column<long>(type: "bigint", nullable: false),
                other_costs = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                purchase_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                subtotal = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                total = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_purchase_receipt", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_purchase_receipt_status", "(status in ('draft', 'confirmed', 'cancelled'))");
                table.ForeignKey(
                    name: "fk_purchase_receipt_financial_category_id",
                    columns: x => new { x.tenant_id, x.financial_category_id },
                    principalTable: "financial_category",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_purchase_receipt_payment_term_id",
                    columns: x => new { x.tenant_id, x.payment_term_id },
                    principalTable: "payment_term",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_purchase_receipt_purchase_order_id",
                    columns: x => new { x.tenant_id, x.purchase_order_id },
                    principalTable: "purchase_order",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_purchase_receipt_supplier_id",
                    columns: x => new { x.tenant_id, x.supplier_id },
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_purchase_receipt_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_purchase_receipt_warehouse_id",
                    columns: x => new { x.tenant_id, x.warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "stock_transfer_item",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                lots = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "('[]')"),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                transfer_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock_transfer_item", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_stock_transfer_item_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_transfer_item_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_stock_transfer_item_transfer_id",
                    columns: x => new { x.tenant_id, x.transfer_id },
                    principalTable: "stock_transfer",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "stock_lot_balance",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                lot_id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock_lot_balance", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_stock_lot_balance_lot_id",
                    columns: x => new { x.tenant_id, x.lot_id },
                    principalTable: "stock_lot",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_lot_balance_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_lot_balance_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_stock_lot_balance_warehouse_id",
                    columns: x => new { x.tenant_id, x.warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "stock_movement_lot",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                lot_id = table.Column<Guid>(type: "uuid", nullable: false),
                movement_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock_movement_lot", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_stock_movement_lot_quantity", "(quantity > 0)");
                table.ForeignKey(
                    name: "fk_stock_movement_lot_lot_id",
                    columns: x => new { x.tenant_id, x.lot_id },
                    principalTable: "stock_lot",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_movement_lot_movement_id",
                    columns: x => new { x.tenant_id, x.movement_id },
                    principalTable: "stock_movement",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_movement_lot_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "support_attachment",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                content_type = table.Column<string>(type: "character varying(100)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                file_name = table.Column<string>(type: "character varying(255)", nullable: false),
                message_id = table.Column<Guid>(type: "uuid", nullable: false),
                size_bytes = table.Column<int>(type: "integer", nullable: false),
                storage_key = table.Column<string>(type: "character varying(500)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_support_attachment", x => x.id);
                table.ForeignKey(
                    name: "fk_support_attachment_message_id",
                    column: x => x.message_id,
                    principalTable: "support_message",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "sales_order_item",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                apportioned_discount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                commission_percent = table.Column<decimal>(type: "numeric(7,4)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                description = table.Column<string>(type: "character varying(255)", nullable: false),
                discount_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                discount_percent = table.Column<decimal>(type: "numeric(7,4)", nullable: false),
                line = table.Column<short>(type: "smallint", nullable: false),
                lots = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "('[]')"),
                notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                sales_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                total = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                unit_code = table.Column<string>(type: "character varying(10)", nullable: true),
                unit_cost = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                unit_price = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_sales_order_item", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_sales_order_item_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_sales_order_item_sales_order_id",
                    columns: x => new { x.tenant_id, x.sales_order_id },
                    principalTable: "sales_order",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_sales_order_item_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "sales_order_payment",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                authorization_code = table.Column<string>(type: "character varying(60)", nullable: true),
                card_brand = table.Column<string>(type: "character varying(30)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                first_due_date = table.Column<DateOnly>(type: "date", nullable: true),
                installments = table.Column<short>(type: "smallint", nullable: false),
                notes = table.Column<string>(type: "character varying(1000)", nullable: true),
                payment_method_id = table.Column<Guid>(type: "uuid", nullable: false),
                pix_txid = table.Column<string>(type: "character varying(100)", nullable: true),
                received_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: true),
                sales_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_sales_order_payment", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_sales_order_payment_payment_method_id",
                    columns: x => new { x.tenant_id, x.payment_method_id },
                    principalTable: "payment_method",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_sales_order_payment_sales_order_id",
                    columns: x => new { x.tenant_id, x.sales_order_id },
                    principalTable: "sales_order",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_sales_order_payment_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "service_order",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                approval_channel = table.Column<string>(type: "character varying(20)", nullable: true),
                approval_status = table.Column<string>(type: "character varying(10)", nullable: true),
                approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                approved_by_name = table.Column<string>(type: "character varying(255)", nullable: true),
                attendant_id = table.Column<Guid>(type: "uuid", nullable: true),
                cancel_reason = table.Column<string>(type: "character varying(1000)", nullable: true),
                cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                code = table.Column<string>(type: "character varying(30)", nullable: false),
                completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                contact_name = table.Column<string>(type: "character varying(255)", nullable: true),
                contact_phone = table.Column<string>(type: "character varying(20)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                customer_notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                customer_signature_path = table.Column<string>(type: "character varying(255)", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                diagnosis = table.Column<string>(type: "character varying(5000)", nullable: true),
                discount_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                internal_notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                number = table.Column<long>(type: "bigint", nullable: false),
                offline_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                other_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                paid_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                priority = table.Column<string>(type: "character varying(10)", nullable: false),
                promised_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                reported_issue = table.Column<string>(type: "character varying(5000)", nullable: false),
                sales_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                service_address = table.Column<string>(type: "jsonb", nullable: true),
                service_location = table.Column<string>(type: "character varying(10)", nullable: false),
                solution = table.Column<string>(type: "character varying(5000)", nullable: true),
                started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "character varying(20)", nullable: false),
                stock_reserved = table.Column<bool>(type: "boolean", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                subtotal_products = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                subtotal_services = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                technician_id = table.Column<Guid>(type: "uuid", nullable: true),
                technician_signature_path = table.Column<string>(type: "character varying(255)", nullable: true),
                total = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                warranty_days = table.Column<int>(type: "integer", nullable: false),
                warranty_until = table.Column<DateOnly>(type: "date", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_service_order", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_service_order_approval_status", "(approval_status in ('pending', 'approved', 'rejected'))");
                table.CheckConstraint("ck_service_order_priority", "(priority in ('low', 'normal', 'high', 'urgent'))");
                table.CheckConstraint("ck_service_order_service_location", "(service_location in ('in_store', 'on_site', 'remote'))");
                table.CheckConstraint("ck_service_order_status", "(status in ('open', 'diagnosing', 'awaiting_approval', 'approved', 'in_progress', 'awaiting_parts', 'completed', 'delivered', 'cancelled'))");
                table.ForeignKey(
                    name: "fk_service_order_customer_id",
                    columns: x => new { x.tenant_id, x.customer_id },
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_service_order_payment_term_id",
                    columns: x => new { x.tenant_id, x.payment_term_id },
                    principalTable: "payment_term",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_service_order_sales_order_id",
                    columns: x => new { x.tenant_id, x.sales_order_id },
                    principalTable: "sales_order",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_service_order_store_id",
                    columns: x => new { x.tenant_id, x.store_id },
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_service_order_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_service_order_warehouse_id",
                    columns: x => new { x.tenant_id, x.warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "financial_transaction",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                balance_after = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                cash_session_id = table.Column<Guid>(type: "uuid", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: true),
                cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                description = table.Column<string>(type: "character varying(255)", nullable: false),
                direction = table.Column<string>(type: "character varying(6)", nullable: false),
                discount_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: true),
                fine_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: true),
                installment_id = table.Column<Guid>(type: "uuid", nullable: true),
                interest_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: true),
                kind = table.Column<string>(type: "character varying(30)", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: true),
                principal_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: true),
                reconciled = table.Column<bool>(type: "boolean", nullable: false),
                reversal_of = table.Column<Guid>(type: "uuid", nullable: true),
                reversed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                transaction_date = table.Column<DateOnly>(type: "date", nullable: false),
                transfer_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_financial_transaction", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_financial_transaction_direction", "(direction in ('credit', 'debit'))");
                table.CheckConstraint("ck_financial_transaction_kind", "(kind in ( 'settlement', 'manual', 'transfer', 'cash_opening', 'cash_withdrawal', 'cash_supply', 'cash_closing_adjustment', 'fee', 'reversal'))");
                table.ForeignKey(
                    name: "fk_financial_transaction_account_id",
                    columns: x => new { x.tenant_id, x.account_id },
                    principalTable: "financial_account",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_transaction_cash_session_id",
                    columns: x => new { x.tenant_id, x.cash_session_id },
                    principalTable: "cash_session",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_transaction_category_id",
                    columns: x => new { x.tenant_id, x.category_id },
                    principalTable: "financial_category",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_transaction_cost_center_id",
                    columns: x => new { x.tenant_id, x.cost_center_id },
                    principalTable: "cost_center",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_transaction_installment_id",
                    columns: x => new { x.tenant_id, x.installment_id },
                    principalTable: "financial_installment",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_transaction_partner_id",
                    columns: x => new { x.tenant_id, x.partner_id },
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_transaction_reversal_of",
                    columns: x => new { x.tenant_id, x.reversal_of },
                    principalTable: "financial_transaction",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_financial_transaction_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "purchase_receipt_item",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                apportioned_costs = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                description = table.Column<string>(type: "character varying(255)", nullable: false),
                discount_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                lots = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "('[]')"),
                new_sale_price = table.Column<decimal>(type: "numeric(15,2)", nullable: true),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                purchase_order_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                total = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                unit_cost = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                update_sale_price = table.Column<bool>(type: "boolean", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_purchase_receipt_item", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_purchase_receipt_item_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_purchase_receipt_item_purchase_order_item_id",
                    columns: x => new { x.tenant_id, x.purchase_order_item_id },
                    principalTable: "purchase_order_item",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_purchase_receipt_item_receipt_id",
                    columns: x => new { x.tenant_id, x.receipt_id },
                    principalTable: "purchase_receipt",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_purchase_receipt_item_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "service_order_answer",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                answer = table.Column<string>(type: "character varying(2000)", nullable: false),
                answer_type = table.Column<string>(type: "character varying(10)", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                line = table.Column<short>(type: "smallint", nullable: false),
                question = table.Column<string>(type: "character varying(500)", nullable: false),
                question_id = table.Column<Guid>(type: "uuid", nullable: false),
                service_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_service_order_answer", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_service_order_answer_answer_type", "(answer_type in ('text', 'yes_no', 'choice'))");
                table.ForeignKey(
                    name: "fk_service_order_answer_question_id",
                    columns: x => new { x.tenant_id, x.question_id },
                    principalTable: "service_order_question",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_service_order_answer_service_order_id",
                    columns: x => new { x.tenant_id, x.service_order_id },
                    principalTable: "service_order",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_service_order_answer_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "service_order_equipment",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                accessories = table.Column<string>(type: "character varying(1000)", nullable: true),
                brand = table.Column<string>(type: "character varying(100)", nullable: true),
                condition = table.Column<string>(type: "character varying(1000)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                equipment_type = table.Column<string>(type: "character varying(100)", nullable: false),
                imei = table.Column<string>(type: "character varying(20)", nullable: true),
                model = table.Column<string>(type: "character varying(100)", nullable: true),
                notes = table.Column<string>(type: "character varying(5000)", nullable: true),
                password_hint = table.Column<string>(type: "character varying(255)", nullable: true),
                serial_number = table.Column<string>(type: "character varying(100)", nullable: true),
                service_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_service_order_equipment", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_service_order_equipment_service_order_id",
                    columns: x => new { x.tenant_id, x.service_order_id },
                    principalTable: "service_order",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_service_order_equipment_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "service_order_item",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                description = table.Column<string>(type: "character varying(255)", nullable: false),
                discount_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                kind = table.Column<string>(type: "character varying(10)", nullable: false),
                line = table.Column<short>(type: "smallint", nullable: false),
                lots = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "('[]')"),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                service_code = table.Column<string>(type: "character varying(10)", nullable: true),
                service_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                stock_applied = table.Column<bool>(type: "boolean", nullable: false),
                technician_id = table.Column<Guid>(type: "uuid", nullable: true),
                total = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                unit_cost = table.Column<decimal>(type: "numeric(15,4)", nullable: false),
                unit_price = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_service_order_item", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_service_order_item_kind", "(kind in ('product', 'service'))");
                table.ForeignKey(
                    name: "fk_service_order_item_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_service_order_item_service_order_id",
                    columns: x => new { x.tenant_id, x.service_order_id },
                    principalTable: "service_order",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_service_order_item_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "service_order_payment",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(15,2)", nullable: false),
                authorization_code = table.Column<string>(type: "character varying(60)", nullable: true),
                card_brand = table.Column<string>(type: "character varying(30)", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                first_due_date = table.Column<DateOnly>(type: "date", nullable: true),
                installments = table.Column<short>(type: "smallint", nullable: false, defaultValueSql: "1"),
                notes = table.Column<string>(type: "character varying(1000)", nullable: true),
                payment_method_id = table.Column<Guid>(type: "uuid", nullable: false),
                pix_txid = table.Column<string>(type: "character varying(100)", nullable: true),
                received_amount = table.Column<decimal>(type: "numeric(15,2)", nullable: true),
                service_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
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
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "service_order_status_history",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                changed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                from_status = table.Column<string>(type: "character varying(20)", nullable: true),
                notes = table.Column<string>(type: "character varying(1000)", nullable: true),
                service_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                to_status = table.Column<string>(type: "character varying(20)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_service_order_status_history", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_service_order_status_history_service_order_id",
                    columns: x => new { x.tenant_id, x.service_order_id },
                    principalTable: "service_order",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_service_order_status_history_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_attachment_entity",
            table: "attachment",
            columns: new[] { "tenant_id", "entity_type", "entity_id" });

        migrationBuilder.CreateIndex(
            name: "ix_audit_record_entity",
            table: "audit_record",
            columns: new[] { "tenant_id", "entity_type", "entity_id", "revision_id" });

        migrationBuilder.CreateIndex(
            name: "ix_audit_record_rev_type",
            table: "audit_record",
            columns: new[] { "tenant_id", "entity_type", "rev_type" });

        migrationBuilder.CreateIndex(
            name: "ix_audit_record_sync_delete",
            table: "audit_record",
            columns: new[] { "tenant_id", "revision_id" },
            filter: "rev_type = 2");

        migrationBuilder.CreateIndex(
            name: "ix_audit_record_trash",
            table: "audit_record",
            columns: new[] { "tenant_id", "entity_type", "revision_id" },
            descending: new[] { false, false, true },
            filter: "rev_type = 2");

        migrationBuilder.CreateIndex(
            name: "ix_audit_revision_user_id",
            table: "audit_revision",
            columns: new[] { "tenant_id", "user_id" });

        migrationBuilder.CreateIndex(
            name: "uq_brand_name",
            table: "brand",
            columns: new[] { "tenant_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_brand_model_brand_id",
            table: "brand_model",
            columns: new[] { "tenant_id", "brand_id" });

        migrationBuilder.CreateIndex(
            name: "uq_brand_model_name_brand_id",
            table: "brand_model",
            columns: new[] { "tenant_id", "name", "brand_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_cash_session_operator_id_status",
            table: "cash_session",
            columns: new[] { "tenant_id", "operator_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_cash_session_sync",
            table: "cash_session",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_cash_session_tenant_id_financial_account_id",
            table: "cash_session",
            columns: new[] { "tenant_id", "financial_account_id" });

        migrationBuilder.CreateIndex(
            name: "ix_cash_session_tenant_id_store_id",
            table: "cash_session",
            columns: new[] { "tenant_id", "store_id" });

        migrationBuilder.CreateIndex(
            name: "uq_cash_session_open",
            table: "cash_session",
            columns: new[] { "tenant_id", "operator_id", "store_id" },
            unique: true,
            filter: "status = 'open'");

        migrationBuilder.CreateIndex(
            name: "uq_color_name",
            table: "color",
            columns: new[] { "tenant_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_company_last_access_at",
            table: "company",
            column: "last_access_at");

        migrationBuilder.CreateIndex(
            name: "ix_company_credit_account_id",
            table: "company_credit",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ix_company_credit_company_id",
            table: "company_credit",
            column: "company_id");

        migrationBuilder.CreateIndex(
            name: "ix_company_credit_invoice_id",
            table: "company_credit",
            column: "invoice_id");

        migrationBuilder.CreateIndex(
            name: "ix_contact_message_closed_by",
            table: "contact_message",
            column: "closed_by");

        migrationBuilder.CreateIndex(
            name: "ix_contact_message_created_at",
            table: "contact_message",
            column: "created_at");

        migrationBuilder.CreateIndex(
            name: "ix_contact_message_status",
            table: "contact_message",
            columns: new[] { "status", "last_activity_at" });

        migrationBuilder.CreateIndex(
            name: "uq_contact_message_number",
            table: "contact_message",
            column: "number",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_contact_reply_account_id",
            table: "contact_reply",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ix_contact_reply_contact_id",
            table: "contact_reply",
            columns: new[] { "contact_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "uq_contract_template_kind",
            table: "contract_template",
            columns: new[] { "tenant_id", "kind" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_custom_user_last_tenant_id",
            table: "custom_user",
            column: "last_tenant_id");

        migrationBuilder.CreateIndex(
            name: "uq_custom_user_email",
            table: "custom_user",
            column: "email",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_email_outbox_send_after",
            table: "email_outbox",
            column: "send_after",
            filter: "status = 'pending'");

        migrationBuilder.CreateIndex(
            name: "ix_financial_account_tenant_id_store_id",
            table: "financial_account",
            columns: new[] { "tenant_id", "store_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_category_parent_id",
            table: "financial_category",
            columns: new[] { "tenant_id", "parent_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_installment_status_due_date",
            table: "financial_installment",
            columns: new[] { "tenant_id", "status", "due_date" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_installment_tenant_id_payment_method_id",
            table: "financial_installment",
            columns: new[] { "tenant_id", "payment_method_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_installment_title_id",
            table: "financial_installment",
            columns: new[] { "tenant_id", "title_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_title_partner_id",
            table: "financial_title",
            columns: new[] { "tenant_id", "partner_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_title_source",
            table: "financial_title",
            columns: new[] { "tenant_id", "source_type", "source_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_title_tenant_id_category_id",
            table: "financial_title",
            columns: new[] { "tenant_id", "category_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_title_tenant_id_cost_center_id",
            table: "financial_title",
            columns: new[] { "tenant_id", "cost_center_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_title_tenant_id_store_id",
            table: "financial_title",
            columns: new[] { "tenant_id", "store_id" });

        migrationBuilder.CreateIndex(
            name: "uq_financial_title_number",
            table: "financial_title",
            columns: new[] { "tenant_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_financial_transaction_account_id_date",
            table: "financial_transaction",
            columns: new[] { "tenant_id", "account_id", "transaction_date" },
            descending: new[] { false, false, true });

        migrationBuilder.CreateIndex(
            name: "ix_financial_transaction_cash_session_id",
            table: "financial_transaction",
            columns: new[] { "tenant_id", "cash_session_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_transaction_date",
            table: "financial_transaction",
            columns: new[] { "tenant_id", "transaction_date", "id" },
            descending: new[] { false, true, true });

        migrationBuilder.CreateIndex(
            name: "ix_financial_transaction_installment_id",
            table: "financial_transaction",
            columns: new[] { "tenant_id", "installment_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_transaction_tenant_id_category_id",
            table: "financial_transaction",
            columns: new[] { "tenant_id", "category_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_transaction_tenant_id_cost_center_id",
            table: "financial_transaction",
            columns: new[] { "tenant_id", "cost_center_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_transaction_tenant_id_partner_id",
            table: "financial_transaction",
            columns: new[] { "tenant_id", "partner_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_transaction_tenant_id_reversal_of",
            table: "financial_transaction",
            columns: new[] { "tenant_id", "reversal_of" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_transaction_transfer_id",
            table: "financial_transaction",
            columns: new[] { "tenant_id", "transfer_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_transfer_tenant_id_from_account_id",
            table: "financial_transfer",
            columns: new[] { "tenant_id", "from_account_id" });

        migrationBuilder.CreateIndex(
            name: "ix_financial_transfer_tenant_id_to_account_id",
            table: "financial_transfer",
            columns: new[] { "tenant_id", "to_account_id" });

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
            columns: new[] { "tenant_id", "kind", "environment", "series", "number" },
            unique: true,
            filter: "((kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text])) AND ((status)::text <> ALL (ARRAY['rejected'::text, 'error'::text]))");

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
            name: "ix_inventory_count_tenant_id_category_id",
            table: "inventory_count",
            columns: new[] { "tenant_id", "category_id" });

        migrationBuilder.CreateIndex(
            name: "ix_inventory_count_tenant_id_warehouse_id",
            table: "inventory_count",
            columns: new[] { "tenant_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "uq_inventory_count_number",
            table: "inventory_count",
            columns: new[] { "tenant_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_inventory_count_item_inventory_count_id",
            table: "inventory_count_item",
            columns: new[] { "tenant_id", "inventory_count_id" });

        migrationBuilder.CreateIndex(
            name: "ix_inventory_count_item_tenant_id_product_id",
            table: "inventory_count_item",
            columns: new[] { "tenant_id", "product_id" });

        migrationBuilder.CreateIndex(
            name: "uq_inventory_count_item_count_product",
            table: "inventory_count_item",
            columns: new[] { "tenant_id", "inventory_count_id", "product_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_invitation_pending",
            table: "invitation",
            columns: new[] { "company_id", "email" },
            unique: true,
            filter: "status = 'pending'");

        migrationBuilder.CreateIndex(
            name: "uq_invitation_token_hash",
            table: "invitation",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_invoice_company_id",
            table: "invoice",
            columns: new[] { "company_id", "period_start" });

        migrationBuilder.CreateIndex(
            name: "ix_invoice_mp_payment_id",
            table: "invoice",
            column: "mp_payment_id");

        migrationBuilder.CreateIndex(
            name: "ix_invoice_plan_id",
            table: "invoice",
            column: "plan_id");

        migrationBuilder.CreateIndex(
            name: "ix_invoice_status",
            table: "invoice",
            columns: new[] { "status", "due_at" });

        migrationBuilder.CreateIndex(
            name: "uq_invoice_number",
            table: "invoice",
            column: "number",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_invoice_period",
            table: "invoice",
            columns: new[] { "company_id", "period_start" },
            unique: true,
            filter: "(status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text])");

        migrationBuilder.CreateIndex(
            name: "ix_invoice_refund_account_id",
            table: "invoice_refund",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ix_invoice_refund_invoice_id",
            table: "invoice_refund",
            column: "invoice_id");

        migrationBuilder.CreateIndex(
            name: "ix_membership_tenant_id_default_store_id",
            table: "membership",
            columns: new[] { "tenant_id", "default_store_id" });

        migrationBuilder.CreateIndex(
            name: "uq_membership_user_id",
            table: "membership",
            columns: new[] { "tenant_id", "user_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_membership_role_role_id",
            table: "membership_role",
            columns: new[] { "tenant_id", "role_id" });

        migrationBuilder.CreateIndex(
            name: "ix_membership_store_store_id",
            table: "membership_store",
            columns: new[] { "tenant_id", "store_id" });

        migrationBuilder.CreateIndex(
            name: "uq_nfce_station_series",
            table: "nfce_station",
            columns: new[] { "tenant_id", "series" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_partner_name",
            table: "partner",
            columns: new[] { "tenant_id", "name" });

        migrationBuilder.CreateIndex(
            name: "ix_partner_sync",
            table: "partner",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_partner_tenant_id_default_payment_term_id",
            table: "partner",
            columns: new[] { "tenant_id", "default_payment_term_id" });

        migrationBuilder.CreateIndex(
            name: "uq_partner_document",
            table: "partner",
            columns: new[] { "tenant_id", "document" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_partner_address_partner_id",
            table: "partner_address",
            columns: new[] { "tenant_id", "partner_id" });

        migrationBuilder.CreateIndex(
            name: "ix_partner_commission_invoice_id",
            table: "partner_commission",
            column: "invoice_id");

        migrationBuilder.CreateIndex(
            name: "ix_partner_commission_partner_id",
            table: "partner_commission",
            columns: new[] { "partner_id", "payout_id" });

        migrationBuilder.CreateIndex(
            name: "ix_partner_commission_payout_id",
            table: "partner_commission",
            column: "payout_id");

        migrationBuilder.CreateIndex(
            name: "uq_partner_commission_invoice",
            table: "partner_commission",
            column: "invoice_id",
            unique: true,
            filter: "amount > 0");

        migrationBuilder.CreateIndex(
            name: "ix_partner_contact_partner_id",
            table: "partner_contact",
            columns: new[] { "tenant_id", "partner_id" });

        migrationBuilder.CreateIndex(
            name: "ix_partner_payout_account_id",
            table: "partner_payout",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ix_partner_payout_partner_id",
            table: "partner_payout",
            column: "partner_id");

        migrationBuilder.CreateIndex(
            name: "ix_password_reset_token_user_id",
            table: "password_reset_token",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "uq_password_reset_token_token_hash",
            table: "password_reset_token",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_payment_event_external_id",
            table: "payment_event",
            columns: new[] { "provider", "external_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_payment_method_tenant_id_financial_account_id",
            table: "payment_method",
            columns: new[] { "tenant_id", "financial_account_id" });

        migrationBuilder.CreateIndex(
            name: "uq_plan_code",
            table: "plan",
            column: "code",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_plan_default",
            table: "plan",
            column: "is_default",
            unique: true,
            filter: "is_default");

        migrationBuilder.CreateIndex(
            name: "ix_platform_account_partner_id",
            table: "platform_account",
            column: "partner_id");

        migrationBuilder.CreateIndex(
            name: "uq_platform_account_email",
            table: "platform_account",
            column: "email",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_platform_audit_account_id",
            table: "platform_audit",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ix_platform_audit_created_at",
            table: "platform_audit",
            column: "created_at");

        migrationBuilder.CreateIndex(
            name: "ix_platform_audit_target",
            table: "platform_audit",
            columns: new[] { "target_type", "target_id" });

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
            name: "uq_platform_partner_referral_code",
            table: "platform_partner",
            column: "referral_code",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_platform_session_account_id",
            table: "platform_session",
            column: "account_id",
            filter: "revoked_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_platform_session_family_id",
            table: "platform_session",
            column: "family_id");

        migrationBuilder.CreateIndex(
            name: "uq_platform_session_token_hash",
            table: "platform_session",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_product_category_id",
            table: "product",
            columns: new[] { "tenant_id", "category_id" });

        migrationBuilder.CreateIndex(
            name: "ix_product_name",
            table: "product",
            columns: new[] { "tenant_id", "name" });

        migrationBuilder.CreateIndex(
            name: "ix_product_sync",
            table: "product",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_product_tenant_id_brand_id",
            table: "product",
            columns: new[] { "tenant_id", "brand_id" });

        migrationBuilder.CreateIndex(
            name: "ix_product_tenant_id_unit_id",
            table: "product",
            columns: new[] { "tenant_id", "unit_id" });

        migrationBuilder.CreateIndex(
            name: "uq_product_barcode",
            table: "product",
            columns: new[] { "tenant_id", "barcode" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_product_sku",
            table: "product",
            columns: new[] { "tenant_id", "sku" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_product_category_parent_id",
            table: "product_category",
            columns: new[] { "tenant_id", "parent_id" });

        migrationBuilder.CreateIndex(
            name: "uq_product_category_slug",
            table: "product_category",
            columns: new[] { "tenant_id", "slug" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_product_image_product_id",
            table: "product_image",
            columns: new[] { "tenant_id", "product_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_order_supplier_id",
            table: "purchase_order",
            columns: new[] { "tenant_id", "supplier_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_order_tenant_id_payment_term_id",
            table: "purchase_order",
            columns: new[] { "tenant_id", "payment_term_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_order_tenant_id_store_id",
            table: "purchase_order",
            columns: new[] { "tenant_id", "store_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_order_tenant_id_warehouse_id",
            table: "purchase_order",
            columns: new[] { "tenant_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "uq_purchase_order_number",
            table: "purchase_order",
            columns: new[] { "tenant_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_purchase_order_item_purchase_order_id",
            table: "purchase_order_item",
            columns: new[] { "tenant_id", "purchase_order_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_order_item_tenant_id_product_id",
            table: "purchase_order_item",
            columns: new[] { "tenant_id", "product_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_receipt_purchase_order_id",
            table: "purchase_receipt",
            columns: new[] { "tenant_id", "purchase_order_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_receipt_tenant_id_financial_category_id",
            table: "purchase_receipt",
            columns: new[] { "tenant_id", "financial_category_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_receipt_tenant_id_payment_term_id",
            table: "purchase_receipt",
            columns: new[] { "tenant_id", "payment_term_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_receipt_tenant_id_supplier_id",
            table: "purchase_receipt",
            columns: new[] { "tenant_id", "supplier_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_receipt_tenant_id_warehouse_id",
            table: "purchase_receipt",
            columns: new[] { "tenant_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "uq_purchase_receipt_invoice_key",
            table: "purchase_receipt",
            columns: new[] { "tenant_id", "invoice_key" },
            unique: true,
            filter: "invoice_key is not null and status <> 'cancelled'");

        migrationBuilder.CreateIndex(
            name: "uq_purchase_receipt_number",
            table: "purchase_receipt",
            columns: new[] { "tenant_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_purchase_receipt_item_receipt_id",
            table: "purchase_receipt_item",
            columns: new[] { "tenant_id", "receipt_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_receipt_item_tenant_id_product_id",
            table: "purchase_receipt_item",
            columns: new[] { "tenant_id", "product_id" });

        migrationBuilder.CreateIndex(
            name: "ix_purchase_receipt_item_tenant_id_purchase_order_item_id",
            table: "purchase_receipt_item",
            columns: new[] { "tenant_id", "purchase_order_item_id" });

        migrationBuilder.CreateIndex(
            name: "ix_refresh_token_company_id",
            table: "refresh_token",
            column: "company_id");

        migrationBuilder.CreateIndex(
            name: "ix_refresh_token_family_id",
            table: "refresh_token",
            column: "family_id");

        migrationBuilder.CreateIndex(
            name: "ix_refresh_token_user_id",
            table: "refresh_token",
            column: "user_id",
            filter: "revoked_at is null");

        migrationBuilder.CreateIndex(
            name: "uq_refresh_token_token_hash",
            table: "refresh_token",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_role_code",
            table: "role",
            columns: new[] { "tenant_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_cash_session_id",
            table: "sales_order",
            columns: new[] { "tenant_id", "cash_session_id" });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_completed_at",
            table: "sales_order",
            columns: new[] { "tenant_id", "completed_at" },
            filter: "status = 'completed'");

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_customer_id",
            table: "sales_order",
            columns: new[] { "tenant_id", "customer_id" });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_issue_date",
            table: "sales_order",
            columns: new[] { "tenant_id", "issue_date" },
            descending: new[] { false, true });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_quote_valid_until",
            table: "sales_order",
            columns: new[] { "tenant_id", "valid_until" },
            filter: "status = 'quote'");

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_seller_id",
            table: "sales_order",
            columns: new[] { "tenant_id", "seller_id" });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_status",
            table: "sales_order",
            columns: new[] { "tenant_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_stock_review",
            table: "sales_order",
            columns: new[] { "tenant_id", "store_id" },
            filter: "stock_review");

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_sync",
            table: "sales_order",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_tenant_id_payment_term_id",
            table: "sales_order",
            columns: new[] { "tenant_id", "payment_term_id" });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_tenant_id_warehouse_id",
            table: "sales_order",
            columns: new[] { "tenant_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "uq_sales_order_number",
            table: "sales_order",
            columns: new[] { "tenant_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_item_product_id",
            table: "sales_order_item",
            columns: new[] { "tenant_id", "product_id" });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_item_sales_order_id",
            table: "sales_order_item",
            columns: new[] { "tenant_id", "sales_order_id" });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_payment_sales_order_id",
            table: "sales_order_payment",
            columns: new[] { "tenant_id", "sales_order_id" });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_payment_tenant_id_payment_method_id",
            table: "sales_order_payment",
            columns: new[] { "tenant_id", "payment_method_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_attendant_id",
            table: "service_order",
            columns: new[] { "tenant_id", "attendant_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_customer_id",
            table: "service_order",
            columns: new[] { "tenant_id", "customer_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_status",
            table: "service_order",
            columns: new[] { "tenant_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_sync",
            table: "service_order",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_technician_id_status",
            table: "service_order",
            columns: new[] { "tenant_id", "technician_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_tenant_id_payment_term_id",
            table: "service_order",
            columns: new[] { "tenant_id", "payment_term_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_tenant_id_sales_order_id",
            table: "service_order",
            columns: new[] { "tenant_id", "sales_order_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_tenant_id_store_id",
            table: "service_order",
            columns: new[] { "tenant_id", "store_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_tenant_id_warehouse_id",
            table: "service_order",
            columns: new[] { "tenant_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "uq_service_order_number",
            table: "service_order",
            columns: new[] { "tenant_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_service_order_answer_question_id",
            table: "service_order_answer",
            columns: new[] { "tenant_id", "question_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_answer_service_order_id",
            table: "service_order_answer",
            columns: new[] { "tenant_id", "service_order_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_equipment_serial_number",
            table: "service_order_equipment",
            columns: new[] { "tenant_id", "serial_number" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_equipment_service_order_id",
            table: "service_order_equipment",
            columns: new[] { "tenant_id", "service_order_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_item_service_order_id",
            table: "service_order_item",
            columns: new[] { "tenant_id", "service_order_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_item_tenant_id_product_id",
            table: "service_order_item",
            columns: new[] { "tenant_id", "product_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_payment_service_order_id",
            table: "service_order_payment",
            columns: new[] { "tenant_id", "service_order_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_payment_tenant_id_payment_method_id",
            table: "service_order_payment",
            columns: new[] { "tenant_id", "payment_method_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_question_position",
            table: "service_order_question",
            columns: new[] { "tenant_id", "position" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_status_history_service_order_id",
            table: "service_order_status_history",
            columns: new[] { "tenant_id", "service_order_id", "changed_at" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_balance_sync",
            table: "stock_balance",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_balance_warehouse_id",
            table: "stock_balance",
            columns: new[] { "tenant_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "uq_stock_balance_product_id_warehouse_id",
            table: "stock_balance",
            columns: new[] { "tenant_id", "product_id", "warehouse_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_stock_lot_code",
            table: "stock_lot",
            columns: new[] { "tenant_id", "code" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_lot_expiration_date",
            table: "stock_lot",
            columns: new[] { "tenant_id", "expiration_date" });

        migrationBuilder.CreateIndex(
            name: "uq_stock_lot_product_id_code",
            table: "stock_lot",
            columns: new[] { "tenant_id", "product_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_stock_lot_balance_product_id_warehouse_id",
            table: "stock_lot_balance",
            columns: new[] { "tenant_id", "product_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_lot_balance_warehouse_id",
            table: "stock_lot_balance",
            columns: new[] { "tenant_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "uq_stock_lot_balance_lot_id_warehouse_id",
            table: "stock_lot_balance",
            columns: new[] { "tenant_id", "lot_id", "warehouse_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_stock_movement_occurred_at",
            table: "stock_movement",
            columns: new[] { "tenant_id", "occurred_at", "id" },
            descending: new[] { false, true, true });

        migrationBuilder.CreateIndex(
            name: "ix_stock_movement_product_id_occurred_at",
            table: "stock_movement",
            columns: new[] { "tenant_id", "product_id", "occurred_at" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_movement_reversal_of",
            table: "stock_movement",
            columns: new[] { "tenant_id", "reversal_of" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_movement_source",
            table: "stock_movement",
            columns: new[] { "tenant_id", "source_type", "source_id" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_movement_tenant_id_warehouse_id",
            table: "stock_movement",
            columns: new[] { "tenant_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_movement_lot_lot_id",
            table: "stock_movement_lot",
            columns: new[] { "tenant_id", "lot_id" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_movement_lot_movement_id",
            table: "stock_movement_lot",
            columns: new[] { "tenant_id", "movement_id" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_transfer_tenant_id_from_warehouse_id",
            table: "stock_transfer",
            columns: new[] { "tenant_id", "from_warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_transfer_tenant_id_to_warehouse_id",
            table: "stock_transfer",
            columns: new[] { "tenant_id", "to_warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "uq_stock_transfer_number",
            table: "stock_transfer",
            columns: new[] { "tenant_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_stock_transfer_item_tenant_id_product_id",
            table: "stock_transfer_item",
            columns: new[] { "tenant_id", "product_id" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_transfer_item_transfer_id",
            table: "stock_transfer_item",
            columns: new[] { "tenant_id", "transfer_id" });

        migrationBuilder.CreateIndex(
            name: "uq_store_headquarters",
            table: "store",
            column: "tenant_id",
            unique: true,
            filter: "is_headquarters");

        migrationBuilder.CreateIndex(
            name: "uq_store_name",
            table: "store",
            columns: new[] { "tenant_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_subscription_next_plan_id",
            table: "subscription",
            column: "next_plan_id");

        migrationBuilder.CreateIndex(
            name: "ix_subscription_partner_id",
            table: "subscription",
            column: "partner_id");

        migrationBuilder.CreateIndex(
            name: "ix_subscription_plan_id",
            table: "subscription",
            column: "plan_id");

        migrationBuilder.CreateIndex(
            name: "ix_subscription_status",
            table: "subscription",
            column: "status");

        migrationBuilder.CreateIndex(
            name: "ix_support_attachment_message_id",
            table: "support_attachment",
            column: "message_id");

        migrationBuilder.CreateIndex(
            name: "ix_support_message_account_id",
            table: "support_message",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ix_support_message_ticket_id",
            table: "support_message",
            columns: new[] { "ticket_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_support_message_user_id",
            table: "support_message",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_support_ticket_account_id",
            table: "support_ticket",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ix_support_ticket_closed_by",
            table: "support_ticket",
            column: "closed_by");

        migrationBuilder.CreateIndex(
            name: "ix_support_ticket_company_id",
            table: "support_ticket",
            columns: new[] { "company_id", "last_message_at" });

        migrationBuilder.CreateIndex(
            name: "ix_support_ticket_status",
            table: "support_ticket",
            columns: new[] { "status", "last_message_at" });

        migrationBuilder.CreateIndex(
            name: "ix_support_ticket_user_id",
            table: "support_ticket",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "uq_support_ticket_number",
            table: "support_ticket",
            column: "number",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_sync_device_user_id",
            table: "sync_device",
            columns: new[] { "tenant_id", "user_id" });

        migrationBuilder.CreateIndex(
            name: "ix_sync_device_user_id1",
            table: "sync_device",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "uq_sync_device_number",
            table: "sync_device",
            columns: new[] { "tenant_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_unit_code",
            table: "unit",
            columns: new[] { "tenant_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_user_company_company_id",
            table: "user_company",
            column: "company_id");

        migrationBuilder.CreateIndex(
            name: "uq_user_company_user_id_company_id",
            table: "user_company",
            columns: new[] { "user_id", "company_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_user_identity_provider_subject",
            table: "user_identity",
            columns: new[] { "provider", "subject" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_user_identity_user_id_provider",
            table: "user_identity",
            columns: new[] { "user_id", "provider" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_warehouse_code",
            table: "warehouse",
            columns: new[] { "tenant_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_warehouse_default",
            table: "warehouse",
            columns: new[] { "tenant_id", "store_id" },
            unique: true,
            filter: "is_default");
        migrationBuilder.Sql("""
            CREATE FUNCTION public.core_tenant(company_key text) RETURNS uuid
            LANGUAGE sql STABLE STRICT PARALLEL SAFE AS $$
                SELECT tenant_id FROM public.company WHERE id = company_key AND deleted_at IS NULL
            $$;

            CREATE FUNCTION public.search_text(value text) RETURNS text
            LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE AS $$
                SELECT lower(public.unaccent('public.unaccent'::regdictionary, value))
            $$;

            ALTER TABLE financial_installment ADD CONSTRAINT uq_financial_installment_title_id_number
                UNIQUE (tenant_id, title_id, installment_number) DEFERRABLE INITIALLY DEFERRED;

            INSERT INTO plan (id, code, name, price, max_users, max_stores, active, public, is_default, sort_order, created_at)
            VALUES
                ('01a1f000-0000-7000-8000-000000000001', 'essencial', 'Essencial', 79.90, 3, 1, true, true, true, 1, now()),
                ('01a1f000-0000-7000-8000-000000000002', 'profissional', 'Profissional', 149.90, 10, 3, true, true, false, 2, now()),
                ('01a1f000-0000-7000-8000-000000000003', 'empresarial', 'Empresarial', 299.90, null, null, true, true, false, 3, now());

            create index ix_product_search_name on product using gin (public.search_text(name) public.gin_trgm_ops);
            create index ix_product_search_sku on product using gin (public.search_text(sku) public.gin_trgm_ops);
            create index ix_product_search_barcode on product using gin (public.search_text(barcode) public.gin_trgm_ops);
            create index ix_partner_search_name on partner using gin (public.search_text(name) public.gin_trgm_ops);
            create index ix_partner_search_trade_name on partner using gin (public.search_text(trade_name) public.gin_trgm_ops);
            create index ix_partner_search_document on partner using gin (public.search_text(document) public.gin_trgm_ops);
            create index ix_partner_search_email on partner using gin (public.search_text(email) public.gin_trgm_ops);
            create index ix_partner_search_phone on partner using gin (public.search_text(phone) public.gin_trgm_ops);
            create index ix_partner_search_mobile on partner using gin (public.search_text(mobile) public.gin_trgm_ops);
            create index ix_sales_order_search_code on sales_order using gin (public.search_text(code) public.gin_trgm_ops);
            create index ix_sales_order_search_customer_name on sales_order using gin (public.search_text(customer_name) public.gin_trgm_ops);
            create index ix_sales_order_search_customer_document on sales_order using gin (public.search_text(customer_document) public.gin_trgm_ops);
            create index ix_financial_title_search_code on financial_title using gin (public.search_text(code) public.gin_trgm_ops);
            create index ix_financial_title_search_description on financial_title using gin (public.search_text(description) public.gin_trgm_ops);
            create index ix_financial_title_search_document_number on financial_title using gin (public.search_text(document_number) public.gin_trgm_ops);
            create index ix_service_order_search_code on service_order using gin (public.search_text(code) public.gin_trgm_ops);
            create index ix_service_order_search_contact_name on service_order using gin (public.search_text(contact_name) public.gin_trgm_ops);
            create index ix_service_order_search_reported_issue on service_order using gin (public.search_text(reported_issue) public.gin_trgm_ops);
            create index ix_service_order_equipment_search_serial_number on service_order_equipment using gin (public.search_text(serial_number) public.gin_trgm_ops);
            create index ix_service_order_equipment_search_imei on service_order_equipment using gin (public.search_text(imei) public.gin_trgm_ops);
            create index ix_service_order_equipment_search_model on service_order_equipment using gin (public.search_text(model) public.gin_trgm_ops);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "acbr_token");

        migrationBuilder.DropTable(
            name: "attachment");

        migrationBuilder.DropTable(
            name: "audit_logs");

        migrationBuilder.DropTable(
            name: "audit_record");

        migrationBuilder.DropTable(
            name: "brand_model");

        migrationBuilder.DropTable(
            name: "color");

        migrationBuilder.DropTable(
            name: "company_credit");

        migrationBuilder.DropTable(
            name: "company_deletion");

        migrationBuilder.DropTable(
            name: "contact_reply");

        migrationBuilder.DropTable(
            name: "contract_template");

        migrationBuilder.DropTable(
            name: "document_sequence");

        migrationBuilder.DropTable(
            name: "email_outbox");

        migrationBuilder.DropTable(
            name: "financial_transaction");

        migrationBuilder.DropTable(
            name: "financial_transfer");

        migrationBuilder.DropTable(
            name: "fiscal_event");

        migrationBuilder.DropTable(
            name: "fiscal_settings");

        migrationBuilder.DropTable(
            name: "inventory_count_item");

        migrationBuilder.DropTable(
            name: "invitation");

        migrationBuilder.DropTable(
            name: "invoice_refund");

        migrationBuilder.DropTable(
            name: "membership_role");

        migrationBuilder.DropTable(
            name: "membership_store");

        migrationBuilder.DropTable(
            name: "nfce_station");

        migrationBuilder.DropTable(
            name: "partner_address");

        migrationBuilder.DropTable(
            name: "partner_commission");

        migrationBuilder.DropTable(
            name: "partner_contact");

        migrationBuilder.DropTable(
            name: "password_reset_token");

        migrationBuilder.DropTable(
            name: "payment_event");

        migrationBuilder.DropTable(
            name: "permission");

        migrationBuilder.DropTable(
            name: "platform_audit");

        migrationBuilder.DropTable(
            name: "platform_fiscal_document");

        migrationBuilder.DropTable(
            name: "platform_fiscal_settings");

        migrationBuilder.DropTable(
            name: "platform_session");

        migrationBuilder.DropTable(
            name: "product_image");

        migrationBuilder.DropTable(
            name: "purchase_receipt_item");

        migrationBuilder.DropTable(
            name: "refresh_token");

        migrationBuilder.DropTable(
            name: "sales_order_item");

        migrationBuilder.DropTable(
            name: "sales_order_payment");

        migrationBuilder.DropTable(
            name: "service_order_answer");

        migrationBuilder.DropTable(
            name: "service_order_equipment");

        migrationBuilder.DropTable(
            name: "service_order_item");

        migrationBuilder.DropTable(
            name: "service_order_payment");

        migrationBuilder.DropTable(
            name: "service_order_status_history");

        migrationBuilder.DropTable(
            name: "stock_balance");

        migrationBuilder.DropTable(
            name: "stock_lot_balance");

        migrationBuilder.DropTable(
            name: "stock_movement_lot");

        migrationBuilder.DropTable(
            name: "stock_transfer_item");

        migrationBuilder.DropTable(
            name: "subscription");

        migrationBuilder.DropTable(
            name: "support_attachment");

        migrationBuilder.DropTable(
            name: "sync_device");

        migrationBuilder.DropTable(
            name: "user_company");

        migrationBuilder.DropTable(
            name: "user_identity");

        migrationBuilder.DropTable(
            name: "audit_revision");

        migrationBuilder.DropTable(
            name: "contact_message");

        migrationBuilder.DropTable(
            name: "financial_installment");

        migrationBuilder.DropTable(
            name: "fiscal_document");

        migrationBuilder.DropTable(
            name: "inventory_count");

        migrationBuilder.DropTable(
            name: "role");

        migrationBuilder.DropTable(
            name: "membership");

        migrationBuilder.DropTable(
            name: "partner_payout");

        migrationBuilder.DropTable(
            name: "invoice");

        migrationBuilder.DropTable(
            name: "purchase_order_item");

        migrationBuilder.DropTable(
            name: "purchase_receipt");

        migrationBuilder.DropTable(
            name: "service_order_question");

        migrationBuilder.DropTable(
            name: "service_order");

        migrationBuilder.DropTable(
            name: "stock_lot");

        migrationBuilder.DropTable(
            name: "stock_movement");

        migrationBuilder.DropTable(
            name: "stock_transfer");

        migrationBuilder.DropTable(
            name: "support_message");

        migrationBuilder.DropTable(
            name: "payment_method");

        migrationBuilder.DropTable(
            name: "financial_title");

        migrationBuilder.DropTable(
            name: "plan");

        migrationBuilder.DropTable(
            name: "purchase_order");

        migrationBuilder.DropTable(
            name: "sales_order");

        migrationBuilder.DropTable(
            name: "product");

        migrationBuilder.DropTable(
            name: "support_ticket");

        migrationBuilder.DropTable(
            name: "financial_category");

        migrationBuilder.DropTable(
            name: "cost_center");

        migrationBuilder.DropTable(
            name: "cash_session");

        migrationBuilder.DropTable(
            name: "partner");

        migrationBuilder.DropTable(
            name: "warehouse");

        migrationBuilder.DropTable(
            name: "brand");

        migrationBuilder.DropTable(
            name: "product_category");

        migrationBuilder.DropTable(
            name: "unit");

        migrationBuilder.DropTable(
            name: "platform_account");

        migrationBuilder.DropTable(
            name: "custom_user");

        migrationBuilder.DropTable(
            name: "financial_account");

        migrationBuilder.DropTable(
            name: "payment_term");

        migrationBuilder.DropTable(
            name: "platform_partner");

        migrationBuilder.DropTable(
            name: "store");

        migrationBuilder.DropTable(
            name: "company");

        migrationBuilder.AlterDatabase()
            .OldAnnotation("Npgsql:PostgresExtension:pg_trgm", ",,")
            .OldAnnotation("Npgsql:PostgresExtension:unaccent", ",,");
        migrationBuilder.Sql("DROP FUNCTION public.search_text(text), public.core_tenant(text)");
    }
}

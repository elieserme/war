using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,")
                .Annotation("Npgsql:PostgresExtension:unaccent", ",,");

            migrationBuilder.CreateTable(
                name: "company",
                columns: table => new
                {
                    id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    legal_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    trade_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    tax_regime = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    state_registration = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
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
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    terms_version = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    logo_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    last_access_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    inactivity_warnings = table.Column<short>(type: "smallint", nullable: false),
                    inactivity_warned_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_company", x => x.id);
                    table.CheckConstraint("ck_company_status", "status in ('active', 'suspended', 'cancelled')");
                    table.CheckConstraint("ck_company_tax_regime", "tax_regime in ('mei', 'simples_nacional', 'simples_excesso', 'lucro_presumido', 'lucro_real')");
                });

            migrationBuilder.CreateTable(
                name: "company_deletion",
                columns: table => new
                {
                    company_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    deleted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    trade_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    last_access_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    users_left = table.Column<int>(type: "integer", nullable: false),
                    files_deleted = table.Column<int>(type: "integer", nullable: false)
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
                    company_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                    to_email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    template = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    attempts = table.Column<short>(type: "smallint", nullable: false),
                    last_error = table.Column<string>(type: "text", nullable: true),
                    send_after = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_email_outbox", x => x.id);
                    table.CheckConstraint("ck_email_outbox_status", "status in ('pending', 'sent', 'failed')");
                });

            migrationBuilder.CreateTable(
                name: "permission",
                columns: table => new
                {
                    code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    module = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_permission", x => x.code);
                });

            migrationBuilder.CreateTable(
                name: "audit_revision",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "brand",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_brand", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_brand_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "color",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    rgb = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_color", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_color_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "cost_center",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cost_center", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_cost_center_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "custom_user",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    password_hash = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    phone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    locale = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    terms_accepted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    password_changed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    avatar_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    last_login_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    last_tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                    failed_login_count = table.Column<int>(type: "integer", nullable: false),
                    locked_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_custom_user", x => x.id);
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
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    key = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    prefix = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    padding = table.Column<short>(type: "smallint", nullable: false),
                    next_value = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_document_sequence", x => new { x.tenant_id, x.key });
                    table.ForeignKey(
                        name: "fk_document_sequence_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "financial_category",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    dre_group = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    is_system = table.Column<bool>(type: "boolean", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_category", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_financial_category_dre_group", "dre_group in ('gross_revenue', 'deductions', 'cogs', 'operating_expenses', 'financial_income', 'financial_expenses', 'other')");
                    table.CheckConstraint("ck_financial_category_kind", "kind in ('income', 'expense')");
                    table.ForeignKey(
                        name: "fk_financial_category_parent_id",
                        columns: x => new { x.tenant_id, x.parent_id },
                        principalTable: "financial_category",
                        principalColumns: new[] { "tenant_id", "id" });
                    table.ForeignKey(
                        name: "fk_financial_category_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "invitation",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    role_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    store_ids = table.Column<List<Guid>>(type: "uuid[]", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    accepted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    accepted_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invitation", x => x.id);
                    table.CheckConstraint("ck_invitation_status", "status in ('pending', 'accepted', 'revoked', 'expired')");
                    table.ForeignKey(
                        name: "fk_invitation_company_id",
                        column: x => x.company_id,
                        principalTable: "company",
                        principalColumn: "id");
                });

            migrationBuilder.CreateTable(
                name: "payment_term",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    installments = table.Column<string>(type: "jsonb", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payment_term", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_payment_term_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "product_category",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    slug = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    description = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    image_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "role",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    is_system = table.Column<bool>(type: "boolean", nullable: false),
                    permission_codes = table.Column<List<string>>(type: "text[]", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_role", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_role_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "store",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    cnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_store", x => new { x.tenant_id, x.id });
                    table.ForeignKey(
                        name: "fk_store_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "unit",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    decimals = table.Column<short>(type: "smallint", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_unit", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_unit_decimals", "decimals between 0 and 4");
                    table.ForeignKey(
                        name: "fk_unit_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "audit_record",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    revision_id = table.Column<long>(type: "bigint", nullable: false),
                    entity_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rev_type = table.Column<short>(type: "smallint", nullable: false),
                    data = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_record", x => new { x.tenant_id, x.revision_id, x.entity_type, x.entity_id });
                    table.CheckConstraint("ck_audit_record_rev_type", "rev_type in (0, 1, 2)");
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "brand_model",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    brand_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "password_reset_token",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    family_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    replaced_by = table.Column<Guid>(type: "uuid", nullable: true),
                    user_agent = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
                name: "user_company",
                columns: table => new
                {
                    membership_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    roles = table.Column<List<string>>(type: "text[]", nullable: false)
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
                name: "partner",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    person_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    document = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    trade_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    state_registration = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ie_indicator = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    municipal_registration = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    birth_date = table.Column<DateOnly>(type: "date", nullable: true),
                    email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    mobile = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    whatsapp = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    is_customer = table.Column<bool>(type: "boolean", nullable: false),
                    is_supplier = table.Column<bool>(type: "boolean", nullable: false),
                    credit_limit = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    default_payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    tags = table.Column<List<string>>(type: "text[]", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_partner_customer_or_supplier", "is_customer or is_supplier");
                    table.CheckConstraint("ck_partner_ie_indicator", "ie_indicator in ('contributor', 'exempt', 'non_contributor')");
                    table.CheckConstraint("ck_partner_person_type", "person_type in ('individual', 'company')");
                    table.ForeignKey(
                        name: "fk_partner_default_payment_term_id",
                        columns: x => new { x.tenant_id, x.default_payment_term_id },
                        principalTable: "payment_term",
                        principalColumns: new[] { "tenant_id", "id" });
                    table.ForeignKey(
                        name: "fk_partner_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "financial_account",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: true),
                    bank_code = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: true),
                    bank_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    agency = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    account_number = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    pix_key = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    opening_balance = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    opening_date = table.Column<DateOnly>(type: "date", nullable: false),
                    current_balance = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_account", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_financial_account_kind", "kind in ('cash', 'checking', 'savings', 'digital_wallet', 'card_receivables', 'investment')");
                    table.ForeignKey(
                        name: "fk_financial_account_store_id",
                        columns: x => new { x.tenant_id, x.store_id },
                        principalTable: "store",
                        principalColumns: new[] { "tenant_id", "id" });
                    table.ForeignKey(
                        name: "fk_financial_account_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "membership",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    is_owner = table.Column<bool>(type: "boolean", nullable: false),
                    job_title = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    commission_percent = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: false),
                    default_store_id = table.Column<Guid>(type: "uuid", nullable: true),
                    joined_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_membership", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_membership_status", "status in ('active', 'suspended')");
                    table.ForeignKey(
                        name: "fk_membership_default_store_id",
                        columns: x => new { x.tenant_id, x.default_store_id },
                        principalTable: "store",
                        principalColumns: new[] { "tenant_id", "id" });
                    table.ForeignKey(
                        name: "fk_membership_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "warehouse",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    allow_sale = table.Column<bool>(type: "boolean", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "product",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    sku = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    barcode = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    description = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    brand_id = table.Column<Guid>(type: "uuid", nullable: true),
                    unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    image_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    cost_price = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    average_cost = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    sale_price = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    promo_price = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: true),
                    promo_starts_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    promo_ends_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    markup_percent = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: true),
                    controls_stock = table.Column<bool>(type: "boolean", nullable: false),
                    min_stock = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    max_stock = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: true),
                    weight_kg = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: true),
                    width_cm = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
                    height_cm = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
                    depth_cm = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
                    location = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ncm = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    cest = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    cfop_default = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    origin = table.Column<short>(type: "smallint", nullable: false),
                    cst_csosn = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: true),
                    service_code = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    warranty_days = table.Column<int>(type: "integer", nullable: true),
                    allow_fraction = table.Column<bool>(type: "boolean", nullable: false),
                    tags = table.Column<List<string>>(type: "text[]", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_product", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_product_kind", "kind in ('product', 'service')");
                    table.CheckConstraint("ck_product_origin", "origin between 0 and 8");
                    table.CheckConstraint("ck_product_warranty_days", "warranty_days >= 0");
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_product_unit_id",
                        columns: x => new { x.tenant_id, x.unit_id },
                        principalTable: "unit",
                        principalColumns: new[] { "tenant_id", "id" });
                });

            migrationBuilder.CreateTable(
                name: "financial_title",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false),
                    code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: true),
                    description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    store_id = table.Column<Guid>(type: "uuid", nullable: true),
                    issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                    competence_date = table.Column<DateOnly>(type: "date", nullable: false),
                    total_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    paid_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    document_number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    source_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_title", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_financial_title_kind", "kind in ('receivable', 'payable')");
                    table.CheckConstraint("ck_financial_title_status", "status in ('open', 'partial', 'paid', 'cancelled')");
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "partner_address",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    zip_code = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    street = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    complement = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    district = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    city = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    city_ibge_code = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    state = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    country = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    is_default = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_partner_address", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_partner_address_kind", "kind in ('main', 'billing', 'shipping', 'other')");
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "partner_contact",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    role = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "cash_session",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    financial_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operator_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    opened_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    opening_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    closed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    closing_amount_declared = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: true),
                    closing_amount_expected = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: true),
                    difference = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: true),
                    closing_summary = table.Column<string>(type: "jsonb", nullable: true),
                    notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cash_session", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_cash_session_status", "status in ('open', 'closed')");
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "financial_transfer",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    to_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    transfer_date = table.Column<DateOnly>(type: "date", nullable: false),
                    description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_transfer", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_financial_transfer_accounts", "from_account_id <> to_account_id");
                    table.ForeignKey(
                        name: "fk_financial_transfer_from_account_id",
                        columns: x => new { x.tenant_id, x.from_account_id },
                        principalTable: "financial_account",
                        principalColumns: new[] { "tenant_id", "id" });
                    table.ForeignKey(
                        name: "fk_financial_transfer_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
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
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    financial_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                    fee_percent = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: false),
                    days_to_settle = table.Column<int>(type: "integer", nullable: false),
                    max_installments = table.Column<short>(type: "smallint", nullable: false),
                    generates_receivable = table.Column<bool>(type: "boolean", nullable: false),
                    allows_change = table.Column<bool>(type: "boolean", nullable: false),
                    available_in_pos = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_payment_method", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_payment_method_kind", "kind in ('cash', 'pix', 'debit_card', 'credit_card', 'bank_slip', 'bank_transfer', 'store_credit', 'voucher', 'other')");
                    table.ForeignKey(
                        name: "fk_payment_method_financial_account_id",
                        columns: x => new { x.tenant_id, x.financial_account_id },
                        principalTable: "financial_account",
                        principalColumns: new[] { "tenant_id", "id" });
                    table.ForeignKey(
                        name: "fk_payment_method_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "membership_role",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    membership_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role_id = table.Column<Guid>(type: "uuid", nullable: false)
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "membership_store",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    membership_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false)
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "inventory_count",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false),
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    scope = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_inventory_count", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_inventory_count_scope", "scope in ('full', 'category', 'selected')");
                    table.CheckConstraint("ck_inventory_count_status", "status in ('open', 'counting', 'closed', 'cancelled')");
                    table.ForeignKey(
                        name: "fk_inventory_count_category_id",
                        columns: x => new { x.tenant_id, x.category_id },
                        principalTable: "product_category",
                        principalColumns: new[] { "tenant_id", "id" });
                    table.ForeignKey(
                        name: "fk_inventory_count_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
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
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false),
                    code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                    expected_date = table.Column<DateOnly>(type: "date", nullable: true),
                    payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subtotal = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    discount_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    freight_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    other_costs = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    internal_notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_order", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_purchase_order_status", "status in ('draft', 'sent', 'partially_received', 'received', 'cancelled')");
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
                        principalColumn: "id",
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
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false),
                    code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    from_warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    to_warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_transfer", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_stock_transfer_status", "status in ('draft', 'completed', 'cancelled')");
                    table.ForeignKey(
                        name: "fk_stock_transfer_from_warehouse_id",
                        columns: x => new { x.tenant_id, x.from_warehouse_id },
                        principalTable: "warehouse",
                        principalColumns: new[] { "tenant_id", "id" });
                    table.ForeignKey(
                        name: "fk_stock_transfer_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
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
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    alt_text = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "stock_balance",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    reserved_quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    average_cost = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    last_movement_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_stock_balance_warehouse_id",
                        columns: x => new { x.tenant_id, x.warehouse_id },
                        principalTable: "warehouse",
                        principalColumns: new[] { "tenant_id", "id" });
                });

            migrationBuilder.CreateTable(
                name: "stock_movement",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    direction = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    reason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    total_cost = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    balance_after = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    average_cost_after = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    source_type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    source_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reversal_of = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "text", nullable: true),
                    occurred_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_movement", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_stock_movement_direction", "direction in ('in', 'out')");
                    table.CheckConstraint("ck_stock_movement_reason", "reason in ( 'initial', 'purchase', 'sale', 'sale_return', 'service_order', 'service_order_return', 'adjustment', 'transfer_in', 'transfer_out', 'inventory', 'loss', 'internal_use', 'reversal')");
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_stock_movement_warehouse_id",
                        columns: x => new { x.tenant_id, x.warehouse_id },
                        principalTable: "warehouse",
                        principalColumns: new[] { "tenant_id", "id" });
                });

            migrationBuilder.CreateTable(
                name: "sales_order",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false),
                    code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    customer_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    customer_document = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    seller_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cash_session_id = table.Column<Guid>(type: "uuid", nullable: true),
                    service_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                    valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                    delivery_date = table.Column<DateOnly>(type: "date", nullable: true),
                    payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                    subtotal = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    discount_percent = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: false),
                    general_discount_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    discount_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    freight_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    other_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    total_cost = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    paid_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    change_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    shipping_address = table.Column<string>(type: "jsonb", nullable: true),
                    notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    internal_notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    approved_discount_by = table.Column<Guid>(type: "uuid", nullable: true),
                    confirmed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_sales_order", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_sales_order_channel", "channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field')");
                    table.CheckConstraint("ck_sales_order_status", "status in ('draft', 'quote', 'confirmed', 'completed', 'cancelled', 'expired')");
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
                        principalColumn: "id",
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
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    title_id = table.Column<Guid>(type: "uuid", nullable: false),
                    installment_number = table.Column<short>(type: "smallint", nullable: false),
                    installments_count = table.Column<short>(type: "smallint", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    paid_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    interest_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    fine_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    discount_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    fee_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    payment_method_id = table.Column<Guid>(type: "uuid", nullable: true),
                    paid_at = table.Column<DateOnly>(type: "date", nullable: true),
                    bar_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    pix_copy_paste = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_installment", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_financial_installment_status", "status in ('open', 'partial', 'paid', 'cancelled')");
                    table.ForeignKey(
                        name: "fk_financial_installment_payment_method_id",
                        columns: x => new { x.tenant_id, x.payment_method_id },
                        principalTable: "payment_method",
                        principalColumns: new[] { "tenant_id", "id" });
                    table.ForeignKey(
                        name: "fk_financial_installment_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "company",
                        principalColumn: "id",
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
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    inventory_count_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    expected_quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: true),
                    counted_quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: true),
                    counted_by = table.Column<Guid>(type: "uuid", nullable: true),
                    counted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "purchase_order_item",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line = table.Column<short>(type: "smallint", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    supplier_sku = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    received_quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    discount_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "purchase_receipt",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false),
                    code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    purchase_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    invoice_number = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    invoice_series = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                    invoice_key = table.Column<string>(type: "character varying(44)", maxLength: 44, nullable: true),
                    invoice_date = table.Column<DateOnly>(type: "date", nullable: true),
                    received_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    subtotal = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    discount_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    freight_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    other_costs = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    generate_payable = table.Column<bool>(type: "boolean", nullable: false),
                    payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                    financial_category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_purchase_receipt", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_purchase_receipt_status", "status in ('draft', 'confirmed', 'cancelled')");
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
                        principalColumn: "id",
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
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    transfer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_stock_transfer_item_transfer_id",
                        columns: x => new { x.tenant_id, x.transfer_id },
                        principalTable: "stock_transfer",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sales_order_item",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sales_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line = table.Column<short>(type: "smallint", nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    unit_code = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    discount_percent = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: false),
                    discount_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    apportioned_discount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    commission_percent = table.Column<decimal>(type: "numeric(7,4)", precision: 7, scale: 4, nullable: false),
                    notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "sales_order_payment",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sales_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payment_method_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    installments = table.Column<short>(type: "smallint", nullable: false),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "service_order",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<long>(type: "bigint", nullable: false),
                    code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    priority = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    contact_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    contact_phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    store_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    technician_id = table.Column<Guid>(type: "uuid", nullable: true),
                    attendant_id = table.Column<Guid>(type: "uuid", nullable: true),
                    service_location = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    service_address = table.Column<string>(type: "jsonb", nullable: true),
                    opened_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    promised_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    delivered_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    reported_issue = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: false),
                    diagnosis = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    solution = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    internal_notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    customer_notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    approval_status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    approved_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    approved_by_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    approval_channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    warranty_days = table.Column<int>(type: "integer", nullable: false),
                    warranty_until = table.Column<DateOnly>(type: "date", nullable: true),
                    subtotal_products = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    subtotal_services = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    discount_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    other_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    paid_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    stock_reserved = table.Column<bool>(type: "boolean", nullable: false),
                    customer_signature_path = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    technician_signature_path = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    sales_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                    payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_order", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_service_order_approval_status", "approval_status in ('pending', 'approved', 'rejected')");
                    table.CheckConstraint("ck_service_order_priority", "priority in ('low', 'normal', 'high', 'urgent')");
                    table.CheckConstraint("ck_service_order_service_location", "service_location in ('in_store', 'on_site', 'remote')");
                    table.CheckConstraint("ck_service_order_status", "status in ('open', 'diagnosing', 'awaiting_approval', 'approved', 'in_progress', 'awaiting_parts', 'completed', 'delivered', 'cancelled')");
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
                        principalColumn: "id",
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
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    direction = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: false),
                    amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    transaction_date = table.Column<DateOnly>(type: "date", nullable: false),
                    description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    category_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cost_center_id = table.Column<Guid>(type: "uuid", nullable: true),
                    partner_id = table.Column<Guid>(type: "uuid", nullable: true),
                    installment_id = table.Column<Guid>(type: "uuid", nullable: true),
                    principal_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: true),
                    interest_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: true),
                    fine_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: true),
                    discount_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: true),
                    transfer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cash_session_id = table.Column<Guid>(type: "uuid", nullable: true),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    reversal_of = table.Column<Guid>(type: "uuid", nullable: true),
                    reversed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    reconciled = table.Column<bool>(type: "boolean", nullable: false),
                    balance_after = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_financial_transaction", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_financial_transaction_direction", "direction in ('credit', 'debit')");
                    table.CheckConstraint("ck_financial_transaction_kind", "kind in ( 'settlement', 'manual', 'transfer', 'cash_opening', 'cash_withdrawal', 'cash_supply', 'cash_closing_adjustment', 'fee', 'reversal')");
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "purchase_receipt_item",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purchase_order_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    discount_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    apportioned_costs = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    update_sale_price = table.Column<bool>(type: "boolean", nullable: false),
                    new_sale_price = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "service_order_equipment",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    equipment_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    brand = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    serial_number = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    imei = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    accessories = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    condition = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    password_hint = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    notes = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "service_order_item",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    line = table.Column<short>(type: "smallint", nullable: false),
                    kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    unit_price = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    discount_amount = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    total = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                    technician_id = table.Column<Guid>(type: "uuid", nullable: true),
                    stock_applied = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service_order_item", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_service_order_item_kind", "kind in ('product', 'service')");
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "service_order_status_history",
                columns: table => new
                {
                    tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    service_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    from_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    to_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    changed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_record_entity",
                table: "audit_record",
                columns: new[] { "tenant_id", "entity_type", "entity_id", "revision_id" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_record_rev_type",
                table: "audit_record",
                columns: new[] { "tenant_id", "entity_type", "rev_type" });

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
                name: "ix_partner_name",
                table: "partner",
                columns: new[] { "tenant_id", "name" });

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
                name: "ix_partner_contact_partner_id",
                table: "partner_contact",
                columns: new[] { "tenant_id", "partner_id" });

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
                name: "ix_payment_method_tenant_id_financial_account_id",
                table: "payment_method",
                columns: new[] { "tenant_id", "financial_account_id" });

            migrationBuilder.CreateIndex(
                name: "ix_product_category_id",
                table: "product",
                columns: new[] { "tenant_id", "category_id" });

            migrationBuilder.CreateIndex(
                name: "ix_product_name",
                table: "product",
                columns: new[] { "tenant_id", "name" });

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
                name: "ix_sales_order_customer_id",
                table: "sales_order",
                columns: new[] { "tenant_id", "customer_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_issue_date",
                table: "sales_order",
                columns: new[] { "tenant_id", "issue_date" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_seller_id",
                table: "sales_order",
                columns: new[] { "tenant_id", "seller_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_status",
                table: "sales_order",
                columns: new[] { "tenant_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_tenant_id_payment_term_id",
                table: "sales_order",
                columns: new[] { "tenant_id", "payment_term_id" });

            migrationBuilder.CreateIndex(
                name: "ix_sales_order_tenant_id_store_id",
                table: "sales_order",
                columns: new[] { "tenant_id", "store_id" });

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
                name: "ix_service_order_customer_id",
                table: "service_order",
                columns: new[] { "tenant_id", "customer_id" });

            migrationBuilder.CreateIndex(
                name: "ix_service_order_status",
                table: "service_order",
                columns: new[] { "tenant_id", "status" });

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
                name: "ix_service_order_status_history_service_order_id",
                table: "service_order_status_history",
                columns: new[] { "tenant_id", "service_order_id", "changed_at" });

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
                name: "uq_store_name",
                table: "store",
                columns: new[] { "tenant_id", "name" },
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

            migrationBuilder.Sql(InitialSql.Up);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(InitialSql.Down);

            migrationBuilder.DropTable(
                name: "audit_record");

            migrationBuilder.DropTable(
                name: "brand_model");

            migrationBuilder.DropTable(
                name: "color");

            migrationBuilder.DropTable(
                name: "company_deletion");

            migrationBuilder.DropTable(
                name: "document_sequence");

            migrationBuilder.DropTable(
                name: "email_outbox");

            migrationBuilder.DropTable(
                name: "financial_transaction");

            migrationBuilder.DropTable(
                name: "financial_transfer");

            migrationBuilder.DropTable(
                name: "inventory_count_item");

            migrationBuilder.DropTable(
                name: "invitation");

            migrationBuilder.DropTable(
                name: "membership_role");

            migrationBuilder.DropTable(
                name: "membership_store");

            migrationBuilder.DropTable(
                name: "partner_address");

            migrationBuilder.DropTable(
                name: "partner_contact");

            migrationBuilder.DropTable(
                name: "password_reset_token");

            migrationBuilder.DropTable(
                name: "permission");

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
                name: "service_order_equipment");

            migrationBuilder.DropTable(
                name: "service_order_item");

            migrationBuilder.DropTable(
                name: "service_order_status_history");

            migrationBuilder.DropTable(
                name: "stock_balance");

            migrationBuilder.DropTable(
                name: "stock_movement");

            migrationBuilder.DropTable(
                name: "stock_transfer_item");

            migrationBuilder.DropTable(
                name: "user_company");

            migrationBuilder.DropTable(
                name: "audit_revision");

            migrationBuilder.DropTable(
                name: "financial_installment");

            migrationBuilder.DropTable(
                name: "inventory_count");

            migrationBuilder.DropTable(
                name: "role");

            migrationBuilder.DropTable(
                name: "membership");

            migrationBuilder.DropTable(
                name: "purchase_order_item");

            migrationBuilder.DropTable(
                name: "purchase_receipt");

            migrationBuilder.DropTable(
                name: "service_order");

            migrationBuilder.DropTable(
                name: "stock_transfer");

            migrationBuilder.DropTable(
                name: "custom_user");

            migrationBuilder.DropTable(
                name: "payment_method");

            migrationBuilder.DropTable(
                name: "financial_title");

            migrationBuilder.DropTable(
                name: "product");

            migrationBuilder.DropTable(
                name: "purchase_order");

            migrationBuilder.DropTable(
                name: "sales_order");

            migrationBuilder.DropTable(
                name: "financial_category");

            migrationBuilder.DropTable(
                name: "cost_center");

            migrationBuilder.DropTable(
                name: "brand");

            migrationBuilder.DropTable(
                name: "product_category");

            migrationBuilder.DropTable(
                name: "unit");

            migrationBuilder.DropTable(
                name: "cash_session");

            migrationBuilder.DropTable(
                name: "partner");

            migrationBuilder.DropTable(
                name: "warehouse");

            migrationBuilder.DropTable(
                name: "financial_account");

            migrationBuilder.DropTable(
                name: "payment_term");

            migrationBuilder.DropTable(
                name: "store");

            migrationBuilder.DropTable(
                name: "company");
        }
    }
}

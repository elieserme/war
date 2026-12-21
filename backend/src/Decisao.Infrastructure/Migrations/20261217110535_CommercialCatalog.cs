using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217110535_CommercialCatalog : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds company-scoped product, pricing and partner data.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "catalog");

        migrationBuilder.CreateTable(
            name: "brand",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                models = table.Column<string>(type: "jsonb", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_brand", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_brand_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "category",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                name = table.Column<string>(type: "text", nullable: false),
                slug = table.Column<string>(type: "text", nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_category", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_category_category_tenant_id_company_id_parent_id",
                    columns: x => new { x.tenant_id, x.company_id, x.parent_id },
                    principalSchema: "catalog",
                    principalTable: "category",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_category_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "change",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                record_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: true),
                entity = table.Column<string>(type: "text", nullable: false),
                payload = table.Column<string>(type: "jsonb", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_change", x => new { x.tenant_id, x.company_id, x.position });
                table.ForeignKey(
                    name: "FK_change_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "color",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                rgb = table.Column<string>(type: "text", nullable: true),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_color", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_color_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "partner",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "text", nullable: true),
                person_type = table.Column<string>(type: "text", nullable: false),
                document = table.Column<string>(type: "text", nullable: true),
                name = table.Column<string>(type: "text", nullable: false),
                trade_name = table.Column<string>(type: "text", nullable: true),
                state_registration = table.Column<string>(type: "text", nullable: true),
                ie_indicator = table.Column<string>(type: "text", nullable: false),
                municipal_registration = table.Column<string>(type: "text", nullable: true),
                birth_date = table.Column<DateOnly>(type: "date", nullable: true),
                email = table.Column<string>(type: "text", nullable: true),
                phone = table.Column<string>(type: "text", nullable: true),
                mobile = table.Column<string>(type: "text", nullable: true),
                whatsapp = table.Column<string>(type: "text", nullable: true),
                is_customer = table.Column<bool>(type: "boolean", nullable: false),
                is_supplier = table.Column<bool>(type: "boolean", nullable: false),
                credit_limit = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                default_payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                notes = table.Column<string>(type: "text", nullable: true),
                tags = table.Column<string[]>(type: "text[]", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                addresses = table.Column<string>(type: "jsonb", nullable: false),
                contacts = table.Column<string>(type: "jsonb", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_partner", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_partner_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "price_list",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_price_list", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_price_list_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "size",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_size", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_size_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "unit",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                description = table.Column<string>(type: "text", nullable: false),
                decimals = table.Column<int>(type: "integer", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_unit", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_unit_scale", "decimals BETWEEN 0 AND 4");
                table.ForeignKey(
                    name: "FK_unit_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "product",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                sku = table.Column<string>(type: "text", nullable: false),
                barcode = table.Column<string>(type: "text", nullable: true),
                name = table.Column<string>(type: "text", nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                category_id = table.Column<Guid>(type: "uuid", nullable: true),
                brand_id = table.Column<Guid>(type: "uuid", nullable: true),
                unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                cost_price = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                average_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                sale_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                promo_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                promo_starts_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                promo_ends_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                markup_percent = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                controls_stock = table.Column<bool>(type: "boolean", nullable: false),
                tracking = table.Column<string>(type: "text", nullable: false),
                min_stock = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                max_stock = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                weight_kg = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                width_cm = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                height_cm = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                depth_cm = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                location = table.Column<string>(type: "text", nullable: true),
                ncm = table.Column<string>(type: "text", nullable: true),
                cest = table.Column<string>(type: "text", nullable: true),
                cfop_default = table.Column<string>(type: "text", nullable: true),
                origin = table.Column<short>(type: "smallint", nullable: false),
                cst_csosn = table.Column<string>(type: "text", nullable: true),
                service_code = table.Column<string>(type: "text", nullable: true),
                warranty_days = table.Column<int>(type: "integer", nullable: true),
                allow_fraction = table.Column<bool>(type: "boolean", nullable: false),
                tags = table.Column<string[]>(type: "text[]", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_product", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_product_price", "sale_price >= 0 AND cost_price >= 0");
                table.ForeignKey(
                    name: "FK_product_brand_tenant_id_company_id_brand_id",
                    columns: x => new { x.tenant_id, x.company_id, x.brand_id },
                    principalSchema: "catalog",
                    principalTable: "brand",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_product_category_tenant_id_company_id_category_id",
                    columns: x => new { x.tenant_id, x.company_id, x.category_id },
                    principalSchema: "catalog",
                    principalTable: "category",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_product_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_product_unit_tenant_id_company_id_unit_id",
                    columns: x => new { x.tenant_id, x.company_id, x.unit_id },
                    principalSchema: "catalog",
                    principalTable: "unit",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "product_variant",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                sku = table.Column<string>(type: "text", nullable: false),
                size_id = table.Column<Guid>(type: "uuid", nullable: true),
                color_id = table.Column<Guid>(type: "uuid", nullable: true),
                sale_price = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                is_default = table.Column<bool>(type: "boolean", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_product_variant", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_variant_default", "is_default = (color_id IS NULL AND size_id IS NULL) AND sale_price >= 0");
                table.ForeignKey(
                    name: "FK_product_variant_color_tenant_id_company_id_color_id",
                    columns: x => new { x.tenant_id, x.company_id, x.color_id },
                    principalSchema: "catalog",
                    principalTable: "color",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_product_variant_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_product_variant_product_tenant_id_company_id_product_id",
                    columns: x => new { x.tenant_id, x.company_id, x.product_id },
                    principalSchema: "catalog",
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_product_variant_size_tenant_id_company_id_size_id",
                    columns: x => new { x.tenant_id, x.company_id, x.size_id },
                    principalSchema: "catalog",
                    principalTable: "size",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "product_package",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                factor = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                is_base = table.Column<bool>(type: "boolean", nullable: false),
                purchase = table.Column<bool>(type: "boolean", nullable: false),
                sale = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_product_package", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_package_factor", "factor > 0 AND (NOT is_base OR factor = 1)");
                table.ForeignKey(
                    name: "FK_product_package_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_product_package_product_variant_tenant_id_company_id_varian~",
                    columns: x => new { x.tenant_id, x.company_id, x.variant_id },
                    principalSchema: "catalog",
                    principalTable: "product_variant",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_product_package_unit_tenant_id_company_id_unit_id",
                    columns: x => new { x.tenant_id, x.company_id, x.unit_id },
                    principalSchema: "catalog",
                    principalTable: "unit",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "price",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                price_list_id = table.Column<Guid>(type: "uuid", nullable: false),
                package_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: true),
                min_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                discount_percent = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                starts_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ends_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_price", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_price_rule", "(amount IS NULL) <> (discount_percent IS NULL) AND amount >= 0 AND\ndiscount_percent BETWEEN 0 AND 100 AND min_quantity > 0 AND starts_at < ends_at");
                table.ForeignKey(
                    name: "FK_price_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_price_price_list_tenant_id_company_id_price_list_id",
                    columns: x => new { x.tenant_id, x.company_id, x.price_list_id },
                    principalSchema: "catalog",
                    principalTable: "price_list",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_price_product_package_tenant_id_company_id_package_id",
                    columns: x => new { x.tenant_id, x.company_id, x.package_id },
                    principalSchema: "catalog",
                    principalTable: "product_package",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_price_store_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "organization",
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "product_barcode",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                package_id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                primary = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_product_barcode", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_product_barcode_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_product_barcode_product_package_tenant_id_company_id_packag~",
                    columns: x => new { x.tenant_id, x.company_id, x.package_id },
                    principalSchema: "catalog",
                    principalTable: "product_package",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_brand_tenant_id_company_id_name",
            schema: "catalog",
            table: "brand",
            columns: new[] { "tenant_id", "company_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_category_tenant_id_company_id_parent_id",
            schema: "catalog",
            table: "category",
            columns: new[] { "tenant_id", "company_id", "parent_id" });

        migrationBuilder.CreateIndex(
            name: "IX_category_tenant_id_company_id_slug",
            schema: "catalog",
            table: "category",
            columns: new[] { "tenant_id", "company_id", "slug" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_change_tenant_id_company_id_entity_record_id_position",
            schema: "catalog",
            table: "change",
            columns: new[] { "tenant_id", "company_id", "entity", "record_id", "position" });

        migrationBuilder.CreateIndex(
            name: "IX_color_tenant_id_company_id_name",
            schema: "catalog",
            table: "color",
            columns: new[] { "tenant_id", "company_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_partner_tenant_id_company_id_code",
            schema: "catalog",
            table: "partner",
            columns: new[] { "tenant_id", "company_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_partner_tenant_id_company_id_document",
            schema: "catalog",
            table: "partner",
            columns: new[] { "tenant_id", "company_id", "document" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_partner_tenant_id_company_id_name",
            schema: "catalog",
            table: "partner",
            columns: new[] { "tenant_id", "company_id", "name" });

        migrationBuilder.CreateIndex(
            name: "IX_price_tenant_id_company_id_package_id_price_list_id_store_i~",
            schema: "catalog",
            table: "price",
            columns: new[] { "tenant_id", "company_id", "package_id", "price_list_id", "store_id", "min_quantity" });

        migrationBuilder.CreateIndex(
            name: "IX_price_tenant_id_company_id_price_list_id",
            schema: "catalog",
            table: "price",
            columns: new[] { "tenant_id", "company_id", "price_list_id" });

        migrationBuilder.CreateIndex(
            name: "IX_price_tenant_id_company_id_store_id",
            schema: "catalog",
            table: "price",
            columns: new[] { "tenant_id", "company_id", "store_id" });

        migrationBuilder.CreateIndex(
            name: "IX_price_list_tenant_id_company_id_name",
            schema: "catalog",
            table: "price_list",
            columns: new[] { "tenant_id", "company_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_product_tenant_id_company_id_brand_id",
            schema: "catalog",
            table: "product",
            columns: new[] { "tenant_id", "company_id", "brand_id" });

        migrationBuilder.CreateIndex(
            name: "IX_product_tenant_id_company_id_category_id",
            schema: "catalog",
            table: "product",
            columns: new[] { "tenant_id", "company_id", "category_id" });

        migrationBuilder.CreateIndex(
            name: "IX_product_tenant_id_company_id_name",
            schema: "catalog",
            table: "product",
            columns: new[] { "tenant_id", "company_id", "name" });

        migrationBuilder.CreateIndex(
            name: "IX_product_tenant_id_company_id_sku",
            schema: "catalog",
            table: "product",
            columns: new[] { "tenant_id", "company_id", "sku" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_product_tenant_id_company_id_unit_id",
            schema: "catalog",
            table: "product",
            columns: new[] { "tenant_id", "company_id", "unit_id" });

        migrationBuilder.CreateIndex(
            name: "IX_product_barcode_tenant_id_company_id_code",
            schema: "catalog",
            table: "product_barcode",
            columns: new[] { "tenant_id", "company_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_product_barcode_tenant_id_company_id_package_id",
            schema: "catalog",
            table: "product_barcode",
            columns: new[] { "tenant_id", "company_id", "package_id" },
            unique: true,
            filter: "\"primary\"");

        migrationBuilder.CreateIndex(
            name: "IX_product_package_tenant_id_company_id_unit_id",
            schema: "catalog",
            table: "product_package",
            columns: new[] { "tenant_id", "company_id", "unit_id" });

        migrationBuilder.CreateIndex(
            name: "IX_product_package_tenant_id_company_id_variant_id",
            schema: "catalog",
            table: "product_package",
            columns: new[] { "tenant_id", "company_id", "variant_id" },
            unique: true,
            filter: "is_base");

        migrationBuilder.CreateIndex(
            name: "IX_product_package_tenant_id_company_id_variant_id_unit_id",
            schema: "catalog",
            table: "product_package",
            columns: new[] { "tenant_id", "company_id", "variant_id", "unit_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_product_variant_tenant_id_company_id_color_id",
            schema: "catalog",
            table: "product_variant",
            columns: new[] { "tenant_id", "company_id", "color_id" });

        migrationBuilder.CreateIndex(
            name: "IX_product_variant_tenant_id_company_id_product_id_color_id_si~",
            schema: "catalog",
            table: "product_variant",
            columns: new[] { "tenant_id", "company_id", "product_id", "color_id", "size_id" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "IX_product_variant_tenant_id_company_id_size_id",
            schema: "catalog",
            table: "product_variant",
            columns: new[] { "tenant_id", "company_id", "size_id" });

        migrationBuilder.CreateIndex(
            name: "IX_product_variant_tenant_id_company_id_sku",
            schema: "catalog",
            table: "product_variant",
            columns: new[] { "tenant_id", "company_id", "sku" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_size_tenant_id_company_id_name",
            schema: "catalog",
            table: "size",
            columns: new[] { "tenant_id", "company_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_unit_tenant_id_company_id_code",
            schema: "catalog",
            table: "unit",
            columns: new[] { "tenant_id", "company_id", "code" },
            unique: true);
        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "unit", "category", "brand", "color", "size", "product",
            "product_variant", "product_package", "product_barcode", "price_list", "price", "partner", "change" })
        {
            migrationBuilder.Sql($"""
                ALTER TABLE catalog.{table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE catalog.{table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_scope ON catalog.{table} USING ({scope}) WITH CHECK ({scope});
                """);
        }
    }

    /// <inheritdoc />
    /// <remarks>Drops catalog data and the relationships between catalog entries.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "change",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "partner",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "price",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "product_barcode",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "price_list",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "product_package",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "product_variant",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "color",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "product",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "size",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "brand",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "category",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "unit",
            schema: "catalog");
    }
}

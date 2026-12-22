using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217163913_Services : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds work orders, equipment history and service evidence.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "service");

        migrationBuilder.AddColumn<Guid>(
            name: "service_order_id",
            schema: "finance",
            table: "title",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "service_order_id",
            schema: "sales",
            table: "sale",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "asset",
            schema: "service",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                equipment_type = table.Column<string>(type: "text", nullable: false),
                serial_number = table.Column<string>(type: "text", nullable: true),
                license_plate = table.Column<string>(type: "text", nullable: true),
                brand = table.Column<string>(type: "text", nullable: true),
                model = table.Column<string>(type: "text", nullable: true),
                imei = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_asset_partner_tenant_id_company_id_customer_id",
                    columns: x => new { x.tenant_id, x.company_id, x.customer_id },
                    principalSchema: "catalog",
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "contract_template",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                body = table.Column<string>(type: "text", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_contract_template", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_contract_template_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "service_order_question",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                question = table.Column<string>(type: "text", nullable: false),
                answer_type = table.Column<string>(type: "text", nullable: false),
                options = table.Column<string[]>(type: "text[]", nullable: false),
                required = table.Column<bool>(type: "boolean", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_service_order_question", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_service_order_question_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "work_order",
            schema: "service",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<long>(type: "bigint", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                attendant_id = table.Column<Guid>(type: "uuid", nullable: false),
                technician_id = table.Column<Guid>(type: "uuid", nullable: true),
                warranty_of = table.Column<Guid>(type: "uuid", nullable: true),
                payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                opened_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                offline_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                promised_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                delivered_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                warranty_until = table.Column<DateOnly>(type: "date", nullable: true),
                fingerprint = table.Column<string>(type: "text", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                priority = table.Column<string>(type: "text", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                stock_reserved = table.Column<bool>(type: "boolean", nullable: false),
                total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                details = table.Column<string>(type: "jsonb", nullable: false),
                lines = table.Column<string>(type: "jsonb", nullable: false),
                history = table.Column<string>(type: "jsonb", nullable: false),
                payments = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_work_order", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_work_total", "total >= 0 AND revision >= 1");
                table.ForeignKey(
                    name: "FK_work_order_company_user_attendant_id_tenant_id_company_id",
                    columns: x => new { x.attendant_id, x.tenant_id, x.company_id },
                    principalSchema: "identity",
                    principalTable: "company_user",
                    principalColumns: new[] { "user_id", "tenant_id", "company_id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_work_order_company_user_technician_id_tenant_id_company_id",
                    columns: x => new { x.technician_id, x.tenant_id, x.company_id },
                    principalSchema: "identity",
                    principalTable: "company_user",
                    principalColumns: new[] { "user_id", "tenant_id", "company_id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_work_order_partner_tenant_id_company_id_customer_id",
                    columns: x => new { x.tenant_id, x.company_id, x.customer_id },
                    principalSchema: "catalog",
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_work_order_payment_term_tenant_id_company_id_payment_term_id",
                    columns: x => new { x.tenant_id, x.company_id, x.payment_term_id },
                    principalSchema: "catalog",
                    principalTable: "payment_term",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_work_order_warehouse_tenant_id_company_id_store_id_warehous~",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id, x.warehouse_id },
                    principalSchema: "inventory",
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_work_order_work_order_tenant_id_company_id_warranty_of",
                    columns: x => new { x.tenant_id, x.company_id, x.warranty_of },
                    principalSchema: "service",
                    principalTable: "work_order",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "asset_visit",
            schema: "service",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                work_order_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_asset_visit", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_asset_visit_asset_tenant_id_company_id_asset_id",
                    columns: x => new { x.tenant_id, x.company_id, x.asset_id },
                    principalSchema: "service",
                    principalTable: "asset",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_asset_visit_work_order_tenant_id_company_id_work_order_id",
                    columns: x => new { x.tenant_id, x.company_id, x.work_order_id },
                    principalSchema: "service",
                    principalTable: "work_order",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "evidence",
            schema: "service",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                work_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                media_type = table.Column<string>(type: "text", nullable: false),
                content = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_evidence", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_evidence_work_order_tenant_id_company_id_work_order_id",
                    columns: x => new { x.tenant_id, x.company_id, x.work_order_id },
                    principalSchema: "service",
                    principalTable: "work_order",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_title_tenant_id_company_id_service_order_id",
            schema: "finance",
            table: "title",
            columns: new[] { "tenant_id", "company_id", "service_order_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_sale_tenant_id_company_id_service_order_id",
            schema: "sales",
            table: "sale",
            columns: new[] { "tenant_id", "company_id", "service_order_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_asset_tenant_id_company_id_customer_id_license_plate",
            schema: "service",
            table: "asset",
            columns: new[] { "tenant_id", "company_id", "customer_id", "license_plate" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_asset_tenant_id_company_id_customer_id_serial_number",
            schema: "service",
            table: "asset",
            columns: new[] { "tenant_id", "company_id", "customer_id", "serial_number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_asset_visit_tenant_id_company_id_asset_id_work_order_id",
            schema: "service",
            table: "asset_visit",
            columns: new[] { "tenant_id", "company_id", "asset_id", "work_order_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_asset_visit_tenant_id_company_id_work_order_id",
            schema: "service",
            table: "asset_visit",
            columns: new[] { "tenant_id", "company_id", "work_order_id" });

        migrationBuilder.CreateIndex(
            name: "IX_contract_template_tenant_id_company_id_kind",
            schema: "catalog",
            table: "contract_template",
            columns: new[] { "tenant_id", "company_id", "kind" },
            unique: true,
            filter: "NOT deleted");

        migrationBuilder.CreateIndex(
            name: "IX_evidence_tenant_id_company_id_work_order_id",
            schema: "service",
            table: "evidence",
            columns: new[] { "tenant_id", "company_id", "work_order_id" });

        migrationBuilder.CreateIndex(
            name: "IX_work_order_attendant_id_tenant_id_company_id",
            schema: "service",
            table: "work_order",
            columns: new[] { "attendant_id", "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "IX_work_order_technician_id_tenant_id_company_id",
            schema: "service",
            table: "work_order",
            columns: new[] { "technician_id", "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "IX_work_order_tenant_id_company_id_customer_id",
            schema: "service",
            table: "work_order",
            columns: new[] { "tenant_id", "company_id", "customer_id" });

        migrationBuilder.CreateIndex(
            name: "IX_work_order_tenant_id_company_id_number",
            schema: "service",
            table: "work_order",
            columns: new[] { "tenant_id", "company_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_work_order_tenant_id_company_id_payment_term_id",
            schema: "service",
            table: "work_order",
            columns: new[] { "tenant_id", "company_id", "payment_term_id" });

        migrationBuilder.CreateIndex(
            name: "IX_work_order_tenant_id_company_id_store_id_status_technician_~",
            schema: "service",
            table: "work_order",
            columns: new[] { "tenant_id", "company_id", "store_id", "status", "technician_id" });

        migrationBuilder.CreateIndex(
            name: "IX_work_order_tenant_id_company_id_store_id_warehouse_id",
            schema: "service",
            table: "work_order",
            columns: new[] { "tenant_id", "company_id", "store_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "IX_work_order_tenant_id_company_id_warranty_of",
            schema: "service",
            table: "work_order",
            columns: new[] { "tenant_id", "company_id", "warranty_of" });

        migrationBuilder.AddForeignKey(
            name: "FK_sale_work_order_tenant_id_company_id_service_order_id",
            schema: "sales",
            table: "sale",
            columns: new[] { "tenant_id", "company_id", "service_order_id" },
            principalSchema: "service",
            principalTable: "work_order",
            principalColumns: new[] { "tenant_id", "company_id", "id" },
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_title_work_order_tenant_id_company_id_service_order_id",
            schema: "finance",
            table: "title",
            columns: new[] { "tenant_id", "company_id", "service_order_id" },
            principalSchema: "service",
            principalTable: "work_order",
            principalColumns: new[] { "tenant_id", "company_id", "id" },
            onDelete: ReferentialAction.Restrict);

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "catalog.service_order_question", "catalog.contract_template",
            "service.asset", "service.work_order", "service.asset_visit", "service.evidence" })
            migrationBuilder.Sql($"""
                ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE {table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_scope ON {table} USING ({scope}) WITH CHECK ({scope});
                """);
    }

    /// <inheritdoc />
    /// <remarks>Removes work order relationships and service history.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_sale_work_order_tenant_id_company_id_service_order_id",
            schema: "sales",
            table: "sale");

        migrationBuilder.DropForeignKey(
            name: "FK_title_work_order_tenant_id_company_id_service_order_id",
            schema: "finance",
            table: "title");

        migrationBuilder.DropTable(
            name: "asset_visit",
            schema: "service");

        migrationBuilder.DropTable(
            name: "contract_template",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "evidence",
            schema: "service");

        migrationBuilder.DropTable(
            name: "service_order_question",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "asset",
            schema: "service");

        migrationBuilder.DropTable(
            name: "work_order",
            schema: "service");

        migrationBuilder.DropIndex(
            name: "IX_title_tenant_id_company_id_service_order_id",
            schema: "finance",
            table: "title");

        migrationBuilder.DropIndex(
            name: "IX_sale_tenant_id_company_id_service_order_id",
            schema: "sales",
            table: "sale");

        migrationBuilder.DropColumn(
            name: "service_order_id",
            schema: "finance",
            table: "title");

        migrationBuilder.DropColumn(
            name: "service_order_id",
            schema: "sales",
            table: "sale");
    }
}

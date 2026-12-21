using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217113953_Purchasing : Migration
{
    /// <inheritdoc />
    /// <remarks>Links supplier orders and receipts to their stock sources.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "purchasing");

        migrationBuilder.CreateTable(
            name: "payment_method",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                financial_account_id = table.Column<Guid>(type: "uuid", nullable: true),
                fee_percent = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                days_to_settle = table.Column<int>(type: "integer", nullable: false),
                max_installments = table.Column<int>(type: "integer", nullable: false),
                generates_receivable = table.Column<bool>(type: "boolean", nullable: false),
                allows_change = table.Column<bool>(type: "boolean", nullable: false),
                available_in_pos = table.Column<bool>(type: "boolean", nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment_method", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_payment_method_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "payment_term",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                installments = table.Column<string>(type: "jsonb", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                create_hash = table.Column<string>(type: "text", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment_term", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_payment_term_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "supplier_code",
            schema: "purchasing",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                package_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_supplier_code", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_supplier_code_partner_tenant_id_company_id_supplier_id",
                    columns: x => new { x.tenant_id, x.company_id, x.supplier_id },
                    principalSchema: "catalog",
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_supplier_code_product_package_tenant_id_company_id_package_~",
                    columns: x => new { x.tenant_id, x.company_id, x.package_id },
                    principalSchema: "catalog",
                    principalTable: "product_package",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "document",
            schema: "purchasing",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                number = table.Column<long>(type: "bigint", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                fingerprint = table.Column<string>(type: "text", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                supplier_id = table.Column<Guid>(type: "uuid", nullable: false),
                supplier_name = table.Column<string>(type: "text", nullable: false),
                origin_id = table.Column<Guid>(type: "uuid", nullable: true),
                payment_term_id = table.Column<Guid>(type: "uuid", nullable: true),
                issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                expected_date = table.Column<DateOnly>(type: "date", nullable: true),
                invoice_date = table.Column<DateOnly>(type: "date", nullable: true),
                invoice_number = table.Column<string>(type: "text", nullable: true),
                invoice_series = table.Column<string>(type: "text", nullable: true),
                invoice_key = table.Column<string>(type: "text", nullable: true),
                freight_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                insurance_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                other_costs = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                discount_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                subtotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                generate_payable = table.Column<bool>(type: "boolean", nullable: false),
                notes = table.Column<string>(type: "text", nullable: true),
                internal_notes = table.Column<string>(type: "text", nullable: true),
                lines = table.Column<string>(type: "jsonb", nullable: false),
                sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                received_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                cancel_reason = table.Column<string>(type: "text", nullable: true),
                approved_price_list_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_document", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_purchase_total", "total >= 0 AND total = subtotal - discount_amount + freight_amount + insurance_amount + other_costs");
                table.ForeignKey(
                    name: "FK_document_document_tenant_id_company_id_origin_id",
                    columns: x => new { x.tenant_id, x.company_id, x.origin_id },
                    principalSchema: "purchasing",
                    principalTable: "document",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_document_partner_tenant_id_company_id_supplier_id",
                    columns: x => new { x.tenant_id, x.company_id, x.supplier_id },
                    principalSchema: "catalog",
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_document_payment_term_tenant_id_company_id_payment_term_id",
                    columns: x => new { x.tenant_id, x.company_id, x.payment_term_id },
                    principalSchema: "catalog",
                    principalTable: "payment_term",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_document_price_list_tenant_id_company_id_approved_price_lis~",
                    columns: x => new { x.tenant_id, x.company_id, x.approved_price_list_id },
                    principalSchema: "catalog",
                    principalTable: "price_list",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_document_warehouse_tenant_id_company_id_store_id_warehouse_~",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id, x.warehouse_id },
                    principalSchema: "inventory",
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "payable",
            schema: "purchasing",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                credited = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                paid = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                cancelled = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payable", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_payable", "amount > 0 AND paid >= 0 AND credited >= 0 AND paid + credited <= amount AND (NOT cancelled OR paid = 0)");
                table.ForeignKey(
                    name: "FK_payable_document_tenant_id_company_id_receipt_id",
                    columns: x => new { x.tenant_id, x.company_id, x.receipt_id },
                    principalSchema: "purchasing",
                    principalTable: "document",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "receipt_allocation",
            schema: "purchasing",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                receipt_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                order_id = table.Column<Guid>(type: "uuid", nullable: false),
                order_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                base_quantity = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                reversed = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_receipt_allocation", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_allocation", "base_quantity > 0 AND receipt_id <> order_id");
                table.ForeignKey(
                    name: "FK_receipt_allocation_document_tenant_id_company_id_order_id",
                    columns: x => new { x.tenant_id, x.company_id, x.order_id },
                    principalSchema: "purchasing",
                    principalTable: "document",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_receipt_allocation_document_tenant_id_company_id_receipt_id",
                    columns: x => new { x.tenant_id, x.company_id, x.receipt_id },
                    principalSchema: "purchasing",
                    principalTable: "document",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_partner_tenant_id_company_id_default_payment_term_id",
            schema: "catalog",
            table: "partner",
            columns: new[] { "tenant_id", "company_id", "default_payment_term_id" });

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_approved_price_list_id",
            schema: "purchasing",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "approved_price_list_id" });

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_invoice_key",
            schema: "purchasing",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "invoice_key" },
            unique: true,
            filter: "status <> 'cancelled'");

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_kind_number1",
            schema: "purchasing",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "kind", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_origin_id",
            schema: "purchasing",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "origin_id" });

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_payment_term_id",
            schema: "purchasing",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "payment_term_id" });

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_store_id_warehouse_id",
            schema: "purchasing",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "store_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_supplier_id",
            schema: "purchasing",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "supplier_id" });

        migrationBuilder.CreateIndex(
            name: "IX_payable_tenant_id_company_id_receipt_id_number",
            schema: "purchasing",
            table: "payable",
            columns: new[] { "tenant_id", "company_id", "receipt_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_receipt_allocation_tenant_id_company_id_order_id",
            schema: "purchasing",
            table: "receipt_allocation",
            columns: new[] { "tenant_id", "company_id", "order_id" });

        migrationBuilder.CreateIndex(
            name: "IX_receipt_allocation_tenant_id_company_id_receipt_id_receipt_~",
            schema: "purchasing",
            table: "receipt_allocation",
            columns: new[] { "tenant_id", "company_id", "receipt_id", "receipt_line_id", "order_id", "order_line_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_supplier_code_tenant_id_company_id_package_id",
            schema: "purchasing",
            table: "supplier_code",
            columns: new[] { "tenant_id", "company_id", "package_id" });

        migrationBuilder.CreateIndex(
            name: "IX_supplier_code_tenant_id_company_id_supplier_id_code",
            schema: "purchasing",
            table: "supplier_code",
            columns: new[] { "tenant_id", "company_id", "supplier_id", "code" },
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "FK_partner_payment_term_tenant_id_company_id_default_payment_t~",
            schema: "catalog",
            table: "partner",
            columns: new[] { "tenant_id", "company_id", "default_payment_term_id" },
            principalSchema: "catalog",
            principalTable: "payment_term",
            principalColumns: new[] { "tenant_id", "company_id", "id" },
            onDelete: ReferentialAction.Restrict);

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "catalog.payment_term", "catalog.payment_method", "purchasing.document",
            "purchasing.supplier_code", "purchasing.payable", "purchasing.receipt_allocation" })
            migrationBuilder.Sql($"""
                ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE {table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_scope ON {table} USING ({scope}) WITH CHECK ({scope});
                """);
    }

    /// <inheritdoc />
    /// <remarks>Detaches purchase relationships before removing the purchasing tables.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_partner_payment_term_tenant_id_company_id_default_payment_t~",
            schema: "catalog",
            table: "partner");

        migrationBuilder.DropTable(
            name: "payable",
            schema: "purchasing");

        migrationBuilder.DropTable(
            name: "payment_method",
            schema: "catalog");

        migrationBuilder.DropTable(
            name: "receipt_allocation",
            schema: "purchasing");

        migrationBuilder.DropTable(
            name: "supplier_code",
            schema: "purchasing");

        migrationBuilder.DropTable(
            name: "document",
            schema: "purchasing");

        migrationBuilder.DropTable(
            name: "payment_term",
            schema: "catalog");

        migrationBuilder.DropIndex(
            name: "IX_partner_tenant_id_company_id_default_payment_term_id",
            schema: "catalog",
            table: "partner");
    }
}

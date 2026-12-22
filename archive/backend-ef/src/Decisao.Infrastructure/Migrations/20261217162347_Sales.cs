using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217162347_Sales : Migration
{
    /// <inheritdoc />
    /// <remarks>Introduces sale snapshots, payments and register activity.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "sales");

        migrationBuilder.AddColumn<Guid>(
            name: "sale_id",
            schema: "finance",
            table: "title",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "cash_session_id",
            schema: "finance",
            table: "cash_entry",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "sale_id",
            schema: "finance",
            table: "cash_entry",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "cash_session",
            schema: "sales",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                operator_id = table.Column<Guid>(type: "uuid", nullable: false),
                financial_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                opened_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                closed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                opening_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                supplies = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                withdrawals = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                cash_sales = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                refunds = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                closing_amount_declared = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                notes = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_cash_session", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_session", "opening_amount >= 0 AND opening_amount + supplies + cash_sales >= withdrawals + refunds");
                table.ForeignKey(
                    name: "FK_cash_session_account_tenant_id_company_id_financial_account~",
                    columns: x => new { x.tenant_id, x.company_id, x.financial_account_id },
                    principalSchema: "finance",
                    principalTable: "account",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_cash_session_store_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "organization",
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "sale",
            schema: "sales",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<long>(type: "bigint", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                seller_id = table.Column<Guid>(type: "uuid", nullable: false),
                customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                cash_session_id = table.Column<Guid>(type: "uuid", nullable: true),
                customer_name = table.Column<string>(type: "text", nullable: true),
                customer_document = table.Column<string>(type: "text", nullable: true),
                notes = table.Column<string>(type: "text", nullable: true),
                internal_notes = table.Column<string>(type: "text", nullable: true),
                channel = table.Column<string>(type: "text", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                fingerprint = table.Column<string>(type: "text", nullable: false),
                issue_date = table.Column<DateOnly>(type: "date", nullable: false),
                valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                offline_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                confirmed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                completed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                cancelled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                approved_discount_by = table.Column<Guid>(type: "uuid", nullable: true),
                cancel_reason = table.Column<string>(type: "text", nullable: true),
                lines = table.Column<string>(type: "jsonb", nullable: false),
                payments = table.Column<string>(type: "jsonb", nullable: false),
                subtotal = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                general_discount_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                discount_percent = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                discount_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                freight_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                other_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                change_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                returned_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sale", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_sale_total", "total = subtotal - discount_amount + freight_amount + other_amount AND total >= returned_amount AND returned_amount >= 0");
                table.ForeignKey(
                    name: "FK_sale_cash_session_tenant_id_company_id_cash_session_id",
                    columns: x => new { x.tenant_id, x.company_id, x.cash_session_id },
                    principalSchema: "sales",
                    principalTable: "cash_session",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_sale_partner_tenant_id_company_id_customer_id",
                    columns: x => new { x.tenant_id, x.company_id, x.customer_id },
                    principalSchema: "catalog",
                    principalTable: "partner",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_sale_warehouse_tenant_id_company_id_store_id_warehouse_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id, x.warehouse_id },
                    principalSchema: "inventory",
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "sale_return",
            schema: "sales",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                cash_session_id = table.Column<Guid>(type: "uuid", nullable: false),
                reason = table.Column<string>(type: "text", nullable: false),
                lines = table.Column<string>(type: "jsonb", nullable: false),
                fingerprint = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sale_return", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_sale_return_cash_session_tenant_id_company_id_cash_session_~",
                    columns: x => new { x.tenant_id, x.company_id, x.cash_session_id },
                    principalSchema: "sales",
                    principalTable: "cash_session",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_sale_return_sale_tenant_id_company_id_sale_id",
                    columns: x => new { x.tenant_id, x.company_id, x.sale_id },
                    principalSchema: "sales",
                    principalTable: "sale",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_title_tenant_id_company_id_sale_id",
            schema: "finance",
            table: "title",
            columns: new[] { "tenant_id", "company_id", "sale_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_cash_entry_tenant_id_company_id_cash_session_id",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "cash_session_id" });

        migrationBuilder.CreateIndex(
            name: "IX_cash_entry_tenant_id_company_id_sale_id",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "sale_id" });

        migrationBuilder.CreateIndex(
            name: "IX_cash_session_tenant_id_company_id_financial_account_id",
            schema: "sales",
            table: "cash_session",
            columns: new[] { "tenant_id", "company_id", "financial_account_id" },
            unique: true,
            filter: "status = 'open'");

        migrationBuilder.CreateIndex(
            name: "IX_cash_session_tenant_id_company_id_store_id_operator_id",
            schema: "sales",
            table: "cash_session",
            columns: new[] { "tenant_id", "company_id", "store_id", "operator_id" },
            unique: true,
            filter: "status = 'open'");

        migrationBuilder.CreateIndex(
            name: "IX_sale_tenant_id_company_id_cash_session_id",
            schema: "sales",
            table: "sale",
            columns: new[] { "tenant_id", "company_id", "cash_session_id" });

        migrationBuilder.CreateIndex(
            name: "IX_sale_tenant_id_company_id_customer_id",
            schema: "sales",
            table: "sale",
            columns: new[] { "tenant_id", "company_id", "customer_id" });

        migrationBuilder.CreateIndex(
            name: "IX_sale_tenant_id_company_id_number",
            schema: "sales",
            table: "sale",
            columns: new[] { "tenant_id", "company_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_sale_tenant_id_company_id_store_id_seller_id_status",
            schema: "sales",
            table: "sale",
            columns: new[] { "tenant_id", "company_id", "store_id", "seller_id", "status" });

        migrationBuilder.CreateIndex(
            name: "IX_sale_tenant_id_company_id_store_id_warehouse_id",
            schema: "sales",
            table: "sale",
            columns: new[] { "tenant_id", "company_id", "store_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "IX_sale_return_tenant_id_company_id_cash_session_id",
            schema: "sales",
            table: "sale_return",
            columns: new[] { "tenant_id", "company_id", "cash_session_id" });

        migrationBuilder.CreateIndex(
            name: "IX_sale_return_tenant_id_company_id_sale_id",
            schema: "sales",
            table: "sale_return",
            columns: new[] { "tenant_id", "company_id", "sale_id" });

        migrationBuilder.AddForeignKey(
            name: "FK_cash_entry_cash_session_tenant_id_company_id_cash_session_id",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "cash_session_id" },
            principalSchema: "sales",
            principalTable: "cash_session",
            principalColumns: new[] { "tenant_id", "company_id", "id" },
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_cash_entry_sale_tenant_id_company_id_sale_id",
            schema: "finance",
            table: "cash_entry",
            columns: new[] { "tenant_id", "company_id", "sale_id" },
            principalSchema: "sales",
            principalTable: "sale",
            principalColumns: new[] { "tenant_id", "company_id", "id" },
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_title_sale_tenant_id_company_id_sale_id",
            schema: "finance",
            table: "title",
            columns: new[] { "tenant_id", "company_id", "sale_id" },
            principalSchema: "sales",
            principalTable: "sale",
            principalColumns: new[] { "tenant_id", "company_id", "id" },
            onDelete: ReferentialAction.Restrict);

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "cash_session", "sale", "sale_return" })
            migrationBuilder.Sql($"""
                ALTER TABLE sales.{table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE sales.{table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_scope ON sales.{table} USING ({scope}) WITH CHECK ({scope});
                """);
    }

    /// <inheritdoc />
    /// <remarks>Removes register and sale relationships before dropping their records.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_cash_entry_cash_session_tenant_id_company_id_cash_session_id",
            schema: "finance",
            table: "cash_entry");

        migrationBuilder.DropForeignKey(
            name: "FK_cash_entry_sale_tenant_id_company_id_sale_id",
            schema: "finance",
            table: "cash_entry");

        migrationBuilder.DropForeignKey(
            name: "FK_title_sale_tenant_id_company_id_sale_id",
            schema: "finance",
            table: "title");

        migrationBuilder.DropTable(
            name: "sale_return",
            schema: "sales");

        migrationBuilder.DropTable(
            name: "sale",
            schema: "sales");

        migrationBuilder.DropTable(
            name: "cash_session",
            schema: "sales");

        migrationBuilder.DropIndex(
            name: "IX_title_tenant_id_company_id_sale_id",
            schema: "finance",
            table: "title");

        migrationBuilder.DropIndex(
            name: "IX_cash_entry_tenant_id_company_id_cash_session_id",
            schema: "finance",
            table: "cash_entry");

        migrationBuilder.DropIndex(
            name: "IX_cash_entry_tenant_id_company_id_sale_id",
            schema: "finance",
            table: "cash_entry");

        migrationBuilder.DropColumn(
            name: "sale_id",
            schema: "finance",
            table: "title");

        migrationBuilder.DropColumn(
            name: "cash_session_id",
            schema: "finance",
            table: "cash_entry");

        migrationBuilder.DropColumn(
            name: "sale_id",
            schema: "finance",
            table: "cash_entry");
    }
}

using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Row level security on the company tables: a row is seen and written only by a session
    /// whose app.tenant_id is its tenant_id (set by the TenantSession interceptor). Forced, so
    /// it also holds for the owner of the tables when the API connects as it; a superuser, a
    /// role with BYPASSRLS and the cascades of the foreign keys are not subject to it.
    /// </summary>
    [DbContext(typeof(AppDbContext))]
    [Migration("20261108030000_RowLevelSecurity")]
    public partial class RowLevelSecurity : Migration
    {
        /// <summary>The company tables of this migration (a later table adds its own policy)</summary>
        private static readonly string[] Tables =
        [
            "audit_revision",
            "audit_record",
            "document_sequence",
            "role",
            "store",
            "membership",
            "membership_role",
            "membership_store",
            "unit",
            "brand",
            "brand_model",
            "color",
            "warehouse",
            "financial_account",
            "payment_method",
            "payment_term",
            "financial_category",
            "product_category",
            "partner",
            "partner_address",
            "partner_contact",
            "product",
            "product_image",
            "stock_balance",
            "stock_movement",
            "stock_transfer",
            "stock_transfer_item",
            "inventory_count",
            "inventory_count_item",
            "cost_center",
            "financial_title",
            "financial_installment",
            "financial_transaction",
            "financial_transfer",
            "purchase_order",
            "purchase_order_item",
            "purchase_receipt",
            "purchase_receipt_item",
            "cash_session",
            "sales_order",
            "sales_order_item",
            "sales_order_payment",
            "service_order",
            "service_order_equipment",
            "service_order_item",
            "service_order_status_history",
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Tables)
            {
                migrationBuilder.Sql($"""
                    alter table {table} enable row level security;
                    alter table {table} force row level security;
                    create policy tenant_isolation on {table}
                        using (tenant_id = current_setting('app.tenant_id', true))
                        with check (tenant_id = current_setting('app.tenant_id', true));
                    """);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var table in Tables)
            {
                migrationBuilder.Sql($"""
                    drop policy if exists tenant_isolation on {table};
                    alter table {table} no force row level security;
                    alter table {table} disable row level security;
                    """);
            }
        }
    }
}

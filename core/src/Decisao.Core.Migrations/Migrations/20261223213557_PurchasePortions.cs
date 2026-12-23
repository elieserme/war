using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223213557_PurchasePortions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_purchase_receipt_status",
            table: "purchase_receipt");

        migrationBuilder.DropCheckConstraint(
            name: "ck_financial_title_status",
            table: "financial_title");

        migrationBuilder.DropCheckConstraint(
            name: "ck_financial_installment_status",
            table: "financial_installment");

        migrationBuilder.AddColumn<decimal>(
            name: "returned_quantity",
            table: "purchase_receipt_item",
            type: "numeric(15,4)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "volume_liters",
            table: "purchase_receipt_item",
            type: "numeric(12,4)",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "weight_kg",
            table: "purchase_receipt_item",
            type: "numeric(12,4)",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "credited_amount",
            table: "financial_title",
            type: "numeric(15,2)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "credited_amount",
            table: "financial_installment",
            type: "numeric(15,2)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddCheckConstraint(
            name: "ck_purchase_receipt_status",
            table: "purchase_receipt",
            sql: "(status in ('draft', 'confirmed', 'partially_returned', 'returned', 'cancelled'))");

        migrationBuilder.AddCheckConstraint(
            name: "ck_financial_title_status",
            table: "financial_title",
            sql: "(status in ('open', 'partial', 'paid', 'credited', 'cancelled'))");

        migrationBuilder.AddCheckConstraint(
            name: "ck_financial_installment_status",
            table: "financial_installment",
            sql: "(status in ('open', 'partial', 'paid', 'credited', 'cancelled'))");

        // PostgreSQL expands SELECT * when creating a view. Append the new columns explicitly.
        foreach (var table in new[] { "financial_title", "financial_installment", "purchase_receipt_item" })
            migrationBuilder.Sql($"CREATE OR REPLACE VIEW public.active_{table} WITH (security_invoker=true) AS SELECT * FROM public.{table} WHERE deleted_at IS NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a backup to preserve receipt and supplier credit history.");
}

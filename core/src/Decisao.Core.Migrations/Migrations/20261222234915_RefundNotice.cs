using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261222234915_RefundNotice : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddUniqueConstraint(
            name: "AK_invoice_tenant_id_company_uuid_id",
            table: "invoice",
            columns: new[] { "tenant_id", "company_uuid", "id" });

        migrationBuilder.CreateTable(
            name: "refund_notice",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                administrator_id = table.Column<Guid>(type: "uuid", nullable: true),
                cumulative_amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                dismissed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                payment_id = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_refund_notice", x => new { x.tenant_id, x.company_uuid, x.id });
                table.CheckConstraint("ck_refund_notice_decision", "cumulative_amount > 0 and (\n  (dismissed_at is null and administrator_id is null and reason is null)\n  or (dismissed_at is not null and administrator_id is not null and reason is not null and length(trim(reason)) > 0))");
                table.ForeignKey(
                    name: "fk_refund_notice_invoice",
                    columns: x => new { x.tenant_id, x.company_uuid, x.invoice_id },
                    principalTable: "invoice",
                    principalColumns: new[] { "tenant_id", "company_uuid", "id" });
                table.ForeignKey(
                    name: "fk_refund_notice_operator",
                    column: x => x.administrator_id,
                    principalTable: "platform_account",
                    principalColumn: "id");
            });

        migrationBuilder.CreateIndex(
            name: "IX_refund_notice_administrator_id",
            table: "refund_notice",
            column: "administrator_id");

        migrationBuilder.CreateIndex(
            name: "uq_refund_notice_amount",
            table: "refund_notice",
            columns: new[] { "tenant_id", "company_uuid", "invoice_id", "payment_id", "cumulative_amount" },
            unique: true);
        migrationBuilder.Sql("""
            CREATE TRIGGER audit_refund_notice AFTER INSERT OR UPDATE OR DELETE ON public.refund_notice
              FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('RefundNotice');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "refund_notice");

        migrationBuilder.DropUniqueConstraint(
            name: "AK_invoice_tenant_id_company_uuid_id",
            table: "invoice");
    }
}

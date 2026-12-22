using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261220130837_RefundNotices : Migration
{
    /// <inheritdoc />
    /// <remarks>Retains provider notices that arrive before the original settlement.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "refund_notice",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                payment_id = table.Column<string>(type: "text", nullable: false),
                cumulative_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                event_id = table.Column<string>(type: "text", nullable: false),
                received_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_refund_notice", x => new { x.tenant_id, x.company_id, x.invoice_id, x.payment_id, x.cumulative_amount });
                table.CheckConstraint("ck_refund_notice_total", "cumulative_amount > 0");
                table.ForeignKey(
                    name: "FK_refund_notice_invoice_tenant_id_company_id_invoice_id",
                    columns: x => new { x.tenant_id, x.company_id, x.invoice_id },
                    principalSchema: "saas",
                    principalTable: "invoice",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_refund_notice_event_id",
            schema: "saas",
            table: "refund_notice",
            column: "event_id",
            unique: true);
        const string scope = "tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid AND company_id = nullif(current_setting('app.company_id',true),'')::uuid";
        migrationBuilder.Sql($"""
            ALTER TABLE saas.refund_notice ENABLE ROW LEVEL SECURITY;
            ALTER TABLE saas.refund_notice FORCE ROW LEVEL SECURITY;
            CREATE POLICY notice_scope ON saas.refund_notice FOR SELECT USING ({scope});
            CREATE POLICY notice_insert ON saas.refund_notice FOR INSERT WITH CHECK ({scope});
            """);
    }

    /// <inheritdoc />
    /// <remarks>Drops unmatched refund evidence, including notices awaiting reconciliation.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "refund_notice",
            schema: "saas");
    }
}

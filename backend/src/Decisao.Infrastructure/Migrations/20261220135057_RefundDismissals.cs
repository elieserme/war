using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261220135057_RefundDismissals : Migration
{
    /// <inheritdoc />
    /// <remarks>Records the justified closure of incompatible refund notices.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "refund_dismissal",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                payment_id = table.Column<string>(type: "text", nullable: false),
                cumulative_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                administrator_id = table.Column<Guid>(type: "uuid", nullable: false),
                reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                dismissed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_refund_dismissal", x => new { x.tenant_id, x.company_id, x.invoice_id, x.payment_id, x.cumulative_amount });
                table.CheckConstraint("ck_refund_dismissal_reason", "length(btrim(reason)) BETWEEN 1 AND 500");
                table.ForeignKey(
                    name: "FK_refund_dismissal_refund_notice_tenant_id_company_id_invoice~",
                    columns: x => new { x.tenant_id, x.company_id, x.invoice_id, x.payment_id, x.cumulative_amount },
                    principalSchema: "saas",
                    principalTable: "refund_notice",
                    principalColumns: new[] { "tenant_id", "company_id", "invoice_id", "payment_id", "cumulative_amount" },
                    onDelete: ReferentialAction.Restrict);
            });
        const string scope = "tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid AND company_id = nullif(current_setting('app.company_id',true),'')::uuid";
        migrationBuilder.Sql($"""
            ALTER TABLE saas.refund_dismissal ENABLE ROW LEVEL SECURITY;
            ALTER TABLE saas.refund_dismissal FORCE ROW LEVEL SECURITY;
            CREATE POLICY dismissal_scope ON saas.refund_dismissal FOR SELECT USING ({scope});
            CREATE POLICY dismissal_insert ON saas.refund_dismissal FOR INSERT WITH CHECK (
                {scope} AND administrator_id = nullif(current_setting('app.platform_actor',true),'')::uuid);
            """);
    }

    /// <inheritdoc />
    /// <remarks>Removes decisions used to exclude dismissed notices from review.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "refund_dismissal",
            schema: "saas");
    }
}

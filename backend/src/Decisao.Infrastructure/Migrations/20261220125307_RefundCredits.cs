using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261220125307_RefundCredits : Migration
{
    /// <inheritdoc />
    /// <remarks>Tracks incremental credit against cumulative provider refunds.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "refund_credit",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                approved_payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                cumulative_amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                event_id = table.Column<string>(type: "text", nullable: false),
                recorded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_refund_credit", x => new { x.tenant_id, x.company_id, x.approved_payment_id, x.cumulative_amount });
                table.CheckConstraint("ck_refund_credit_amount", "amount > 0 AND cumulative_amount >= amount");
                table.ForeignKey(
                    name: "FK_refund_credit_payment_tenant_id_company_id_approved_payment~",
                    columns: x => new { x.tenant_id, x.company_id, x.approved_payment_id },
                    principalSchema: "saas",
                    principalTable: "payment",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_refund_credit_event_id",
            schema: "saas",
            table: "refund_credit",
            column: "event_id",
            unique: true);
        const string scope = "tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid AND company_id = nullif(current_setting('app.company_id',true),'')::uuid";
        migrationBuilder.Sql($"""
            ALTER TABLE saas.refund_credit ENABLE ROW LEVEL SECURITY;
            ALTER TABLE saas.refund_credit FORCE ROW LEVEL SECURITY;
            CREATE POLICY credit_scope ON saas.refund_credit FOR SELECT USING ({scope});
            CREATE POLICY credit_insert ON saas.refund_credit FOR INSERT WITH CHECK ({scope});
            """);
    }

    /// <inheritdoc />
    /// <remarks>Drops the history used to distinguish earlier credit from the latest refund.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "refund_credit",
            schema: "saas");
    }
}

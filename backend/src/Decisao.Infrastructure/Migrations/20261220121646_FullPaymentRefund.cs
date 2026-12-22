using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261220121646_FullPaymentRefund : Migration
{
    /// <inheritdoc />
    /// <remarks>Excludes fully refunded purchases from available capacity.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "payment_refund",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                approved_payment_id = table.Column<Guid>(type: "uuid", nullable: false),
                event_id = table.Column<string>(type: "text", nullable: false),
                refunded_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment_refund", x => new { x.tenant_id, x.company_id, x.approved_payment_id });
                table.ForeignKey(
                    name: "FK_payment_refund_payment_tenant_id_company_id_approved_paymen~",
                    columns: x => new { x.tenant_id, x.company_id, x.approved_payment_id },
                    principalSchema: "saas",
                    principalTable: "payment",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_payment_refund_event_id",
            schema: "saas",
            table: "payment_refund",
            column: "event_id",
            unique: true);
        const string scope = "tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid AND company_id = nullif(current_setting('app.company_id',true),'')::uuid";
        migrationBuilder.Sql($"""
            ALTER TABLE saas.payment_refund ENABLE ROW LEVEL SECURITY;
            ALTER TABLE saas.payment_refund FORCE ROW LEVEL SECURITY;
            CREATE POLICY refund_scope ON saas.payment_refund FOR SELECT USING ({scope});
            CREATE POLICY refund_insert ON saas.payment_refund FOR INSERT WITH CHECK ({scope});
            """);
        ConfigureCapacity(migrationBuilder, true);
    }

    /// <inheritdoc />
    /// <remarks>Restores the earlier capacity calculation and removes full-refund tracking.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        ConfigureCapacity(migrationBuilder, false);
        migrationBuilder.DropTable(
            name: "payment_refund",
            schema: "saas");
    }

    /// <summary>Selects the pre- or post-migration capacity calculation for FullPaymentRefund.</summary>
    private static void ConfigureCapacity(MigrationBuilder migrationBuilder, bool excludeRefunds)
    {
        var filter = excludeRefunds ? """
            AND NOT EXISTS (
                SELECT 1 FROM saas.payment p
                JOIN saas.payment_refund r ON (r.tenant_id,r.company_id,r.approved_payment_id) = (p.tenant_id,p.company_id,p.id)
                WHERE (p.tenant_id,p.company_id,p.invoice_id) = (a.tenant_id,a.company_id,a.invoice_id)
                  AND (r.refunded_at AT TIME ZONE 'America/Sao_Paulo')::date <= on_day)
            """ : "";
        migrationBuilder.Sql($"""
            CREATE OR REPLACE FUNCTION saas.additional_seats(on_day date) RETURNS bigint
                LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp SET row_security = off
                AS $body$
                    SELECT coalesce(sum(a.quantity), 0) FROM saas.seat_addon a
                    WHERE a.tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid
                      AND a.activation_date <= on_day AND on_day < a.renewal_date
                      {filter}
                $body$;
            """);
    }
}

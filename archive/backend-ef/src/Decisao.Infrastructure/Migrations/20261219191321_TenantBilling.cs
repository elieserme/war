using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261219191321_TenantBilling : Migration
{
    /// <inheritdoc />
    /// <remarks>Introduces tenant billing state and capacity reservations.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "subscription",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                plan_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                user_limit = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_subscription", x => x.tenant_id);
                table.CheckConstraint("ck_subscription_users", "user_limit > 0");
                table.ForeignKey(
                    name: "FK_subscription_tenant_tenant_id",
                    column: x => x.tenant_id,
                    principalSchema: "saas",
                    principalTable: "tenant",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "invoice",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                total = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_invoice", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_invoice_total", "total > 0");
                table.ForeignKey(
                    name: "FK_invoice_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_invoice_subscription_tenant_id",
                    column: x => x.tenant_id,
                    principalSchema: "saas",
                    principalTable: "subscription",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "seat_reservation",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_seat_reservation", x => new { x.tenant_id, x.subject_id });
                table.ForeignKey(
                    name: "FK_seat_reservation_subscription_tenant_id",
                    column: x => x.tenant_id,
                    principalSchema: "saas",
                    principalTable: "subscription",
                    principalColumn: "tenant_id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "payment",
            schema: "saas",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                event_id = table.Column<string>(type: "text", nullable: false),
                payment_id = table.Column<string>(type: "text", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                approved_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_payment_amount", "amount > 0");
                table.ForeignKey(
                    name: "FK_payment_invoice_tenant_id_company_id_invoice_id",
                    columns: x => new { x.tenant_id, x.company_id, x.invoice_id },
                    principalSchema: "saas",
                    principalTable: "invoice",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_payment_event_id",
            schema: "saas",
            table: "payment",
            column: "event_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_payment_payment_id",
            schema: "saas",
            table: "payment",
            column: "payment_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_payment_tenant_id_company_id_invoice_id",
            schema: "saas",
            table: "payment",
            columns: new[] { "tenant_id", "company_id", "invoice_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_seat_reservation_tenant_id_expires_at",
            schema: "saas",
            table: "seat_reservation",
            columns: new[] { "tenant_id", "expires_at" });

        const string tenant = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid";
        const string company = tenant + " AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "subscription", "seat_reservation", "invoice", "payment" })
        {
            var scope = table is "invoice" or "payment" ? company : tenant;
            migrationBuilder.Sql($"""
                ALTER TABLE saas.{table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE saas.{table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY scoped_read ON saas.{table} FOR SELECT USING ({scope});
                CREATE POLICY scoped_add ON saas.{table} FOR INSERT WITH CHECK ({scope});
                """);
        }
        migrationBuilder.Sql($"CREATE POLICY renew_seat ON saas.seat_reservation FOR UPDATE USING ({tenant}) WITH CHECK ({tenant})");
    }

    /// <inheritdoc />
    /// <remarks>Drops billing records and reservations for the tenant.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "payment",
            schema: "saas");

        migrationBuilder.DropTable(
            name: "seat_reservation",
            schema: "saas");

        migrationBuilder.DropTable(
            name: "invoice",
            schema: "saas");

        migrationBuilder.DropTable(
            name: "subscription",
            schema: "saas");
    }
}

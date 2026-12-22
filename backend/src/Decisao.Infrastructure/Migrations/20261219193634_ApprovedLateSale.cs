using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261219193634_ApprovedLateSale : Migration
{
    /// <inheritdoc />
    /// <remarks>Records approval for posting a delayed sale in an open period.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "late_sale_approval",
            schema: "ledger",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                seller_id = table.Column<Guid>(type: "uuid", nullable: false),
                reviewer_id = table.Column<Guid>(type: "uuid", nullable: false),
                original_date = table.Column<DateOnly>(type: "date", nullable: false),
                posting_date = table.Column<DateOnly>(type: "date", nullable: false),
                amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                fingerprint = table.Column<string>(type: "text", nullable: false),
                reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                approved_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                cash_account_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_late_sale_approval", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_late_sale", "posting_date > original_date AND amount > 0 AND revision > 0 AND length(trim(reason)) > 0");
                table.ForeignKey(
                    name: "FK_late_sale_approval_account_tenant_id_company_id_cash_accoun~",
                    columns: x => new { x.tenant_id, x.company_id, x.cash_account_id },
                    principalSchema: "finance",
                    principalTable: "account",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_late_sale_approval_store_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "organization",
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_late_sale_approval_tenant_id_company_id_cash_account_id",
            schema: "ledger",
            table: "late_sale_approval",
            columns: new[] { "tenant_id", "company_id", "cash_account_id" });

        migrationBuilder.CreateIndex(
            name: "IX_late_sale_approval_tenant_id_company_id_sale_id_revision",
            schema: "ledger",
            table: "late_sale_approval",
            columns: new[] { "tenant_id", "company_id", "sale_id", "revision" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_late_sale_approval_tenant_id_company_id_store_id",
            schema: "ledger",
            table: "late_sale_approval",
            columns: new[] { "tenant_id", "company_id", "store_id" });
        const string scope = "tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid AND company_id = nullif(current_setting('app.company_id',true),'')::uuid";
        migrationBuilder.Sql($"""
            ALTER TABLE ledger.late_sale_approval ENABLE ROW LEVEL SECURITY;
            ALTER TABLE ledger.late_sale_approval FORCE ROW LEVEL SECURITY;
            CREATE POLICY approval_read ON ledger.late_sale_approval FOR SELECT USING ({scope});
            CREATE POLICY approval_add ON ledger.late_sale_approval FOR INSERT WITH CHECK ({scope});
            """);
    }

    /// <inheritdoc />
    /// <remarks>Removes the link between delayed sales and accounting decisions.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "late_sale_approval",
            schema: "ledger");
    }
}

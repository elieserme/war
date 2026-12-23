using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223131019_NfceDispatch : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "nfce_dispatch",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                access_key = table.Column<string>(type: "character varying(44)", maxLength: 44, nullable: false),
                attempts = table.Column<int>(type: "integer", nullable: false),
                cancel_attempts = table.Column<int>(type: "integer", nullable: false),
                cancel_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                cancel_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                rechecked = table.Column<bool>(type: "boolean", nullable: false),
                sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_nfce_dispatch", x => new { x.tenant_id, x.company_uuid, x.document_id });
                table.CheckConstraint("ck_nfce_dispatch", "access_key ~ '^[0-9]{44}$' and attempts >= 0 and cancel_attempts >= 0\nand status in ('pending','lookup','review','rejected','authorized')\nand (cancel_status is null or (status = 'authorized'\n    and cancel_status in ('pending','lookup','review','rejected','cancelled')))");
                table.ForeignKey(
                    name: "fk_nfce_dispatch_issuer",
                    columns: x => new { x.tenant_id, x.company_uuid, x.store_id },
                    principalTable: "fiscal_issuer",
                    principalColumns: new[] { "tenant_id", "company_uuid", "id" });
                table.ForeignKey(
                    name: "fk_nfce_dispatch_sale",
                    columns: x => new { x.company_uuid, x.sale_id },
                    principalTable: "sales_order",
                    principalColumns: new[] { "company_uuid", "id" });
            });

        migrationBuilder.CreateIndex(
            name: "IX_nfce_dispatch_company_uuid_sale_id",
            table: "nfce_dispatch",
            columns: new[] { "company_uuid", "sale_id" });

        migrationBuilder.CreateIndex(
            name: "ix_nfce_dispatch_store",
            table: "nfce_dispatch",
            columns: new[] { "tenant_id", "company_uuid", "store_id", "document_id" });

        migrationBuilder.CreateIndex(
            name: "uq_nfce_dispatch_key",
            table: "nfce_dispatch",
            columns: new[] { "tenant_id", "company_uuid", "access_key" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "nfce_dispatch");
    }
}

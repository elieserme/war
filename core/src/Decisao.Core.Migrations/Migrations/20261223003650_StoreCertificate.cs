using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223003650_StoreCertificate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "store_certificate",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<byte[]>(type: "bytea", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                valid_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                valid_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_store_certificate", x => new { x.tenant_id, x.company_uuid, x.id });
                table.CheckConstraint("ck_store_certificate", "valid_until > valid_from and fingerprint ~ '^[0-9A-F]{64}$' and octet_length(body) > 28");
                table.ForeignKey(
                    name: "fk_store_certificate_issuer",
                    columns: x => new { x.tenant_id, x.company_uuid, x.id },
                    principalTable: "fiscal_issuer",
                    principalColumns: new[] { "tenant_id", "company_uuid", "id" });
            });
        migrationBuilder.Sql("""
            CREATE TRIGGER audit_store_certificate AFTER INSERT OR UPDATE OR DELETE ON public.store_certificate
              FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('StoreCertificate');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "store_certificate");
    }
}

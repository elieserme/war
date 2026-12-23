using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223140035_NfceSignature : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "nfce_signature",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<byte[]>(type: "bytea", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_nfce_signature", x => new { x.tenant_id, x.company_uuid, x.id });
                table.CheckConstraint("ck_nfce_signature", "id <> document_id and digest ~ '^[0-9A-F]{64}$' and fingerprint ~ '^[0-9A-F]{64}$'\nand request_hash ~ '^[0-9A-F]{64}$' and octet_length(body) > 28");
                table.ForeignKey(
                    name: "fk_nfce_signature_document",
                    columns: x => new { x.tenant_id, x.company_uuid, x.document_id },
                    principalTable: "nfce_contingency",
                    principalColumns: new[] { "tenant_id", "company_uuid", "id" });
            });

        migrationBuilder.CreateIndex(
            name: "ix_nfce_signature_store",
            table: "nfce_signature",
            columns: new[] { "tenant_id", "company_uuid", "store_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "uq_nfce_signature_document",
            table: "nfce_signature",
            columns: new[] { "tenant_id", "company_uuid", "document_id" },
            unique: true);

        migrationBuilder.Sql("""
            CREATE TRIGGER audit_nfce_signature AFTER INSERT OR UPDATE OR DELETE ON public.nfce_signature
              FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('NfceSignature');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "nfce_signature");
    }
}

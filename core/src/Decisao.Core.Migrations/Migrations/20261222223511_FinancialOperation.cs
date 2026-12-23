using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261222223511_FinancialOperation : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "financial_operation",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                request_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_financial_operation", x => new { x.tenant_id, x.company_uuid, x.id });
                table.ForeignKey(
                    name: "fk_financial_operation_tenant_company",
                    columns: x => new { x.tenant_id, x.company_uuid },
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "company_uuid" });
            });
        migrationBuilder.Sql("""
            CREATE TRIGGER audit_financial_operation AFTER INSERT ON public.financial_operation
                FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FinancialOperation');
            CREATE TRIGGER immutable_financial_operation BEFORE UPDATE OR DELETE ON public.financial_operation
                FOR EACH ROW EXECUTE FUNCTION public.core_audit_immutable();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "financial_operation");
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215011157_ContractTemplates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "contract_template",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                body = table.Column<string>(type: "character varying(50000)", maxLength: 50000, nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contract_template", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_contract_template_kind", "kind in ('sale', 'service_order')");
                table.ForeignKey(
                    name: "fk_contract_template_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "uq_contract_template_kind",
            table: "contract_template",
            columns: new[] { "tenant_id", "kind" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "contract_template");
    }
}

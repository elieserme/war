using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215010742_ServiceOrderQuestions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "offline_at",
            table: "service_order",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "service_order_question",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                question = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                answer_type = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false, defaultValue: "text"),
                options = table.Column<List<string>>(type: "text[]", nullable: false, defaultValueSql: "'{}'"),
                required = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                position = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_service_order_question", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_service_order_question_answer_type", "answer_type in ('text', 'yes_no', 'choice')");
                table.ForeignKey(
                    name: "fk_service_order_question_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "service_order_answer",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                service_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                line = table.Column<short>(type: "smallint", nullable: false),
                question_id = table.Column<Guid>(type: "uuid", nullable: false),
                question = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                answer_type = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                answer = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_service_order_answer", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_service_order_answer_answer_type", "answer_type in ('text', 'yes_no', 'choice')");
                table.ForeignKey(
                    name: "fk_service_order_answer_question_id",
                    columns: x => new { x.tenant_id, x.question_id },
                    principalTable: "service_order_question",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_service_order_answer_service_order_id",
                    columns: x => new { x.tenant_id, x.service_order_id },
                    principalTable: "service_order",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_service_order_answer_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_answer_question_id",
            table: "service_order_answer",
            columns: new[] { "tenant_id", "question_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_answer_service_order_id",
            table: "service_order_answer",
            columns: new[] { "tenant_id", "service_order_id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_question_position",
            table: "service_order_question",
            columns: new[] { "tenant_id", "position" });
            // The permissions the Go API added since (auth/catalog), for the roles of the companies
        // that exist; the owner passes every check already. As its migrations: support_manage,
        // fiscal_settings, fiscal_documents, sync_device, service_order_questions, contract_templates
        migrationBuilder.Sql("""
            UPDATE role SET permission_codes = array_append(permission_codes, 'support.manage')
            WHERE tenant_id IS NOT NULL AND is_system AND code = 'admin' AND NOT ('support.manage' = ANY (permission_codes));
            UPDATE role SET permission_codes = array_cat(permission_codes, ARRAY['fiscal.read', 'fiscal.manage']::text[])
            WHERE tenant_id IS NOT NULL AND is_system AND code = 'admin' AND NOT ('fiscal.manage' = ANY (permission_codes));
            UPDATE role SET permission_codes = array_append(permission_codes, 'fiscal.read')
            WHERE tenant_id IS NOT NULL AND is_system AND code = 'manager' AND NOT ('fiscal.read' = ANY (permission_codes));
            UPDATE role SET permission_codes = array_append(permission_codes, 'fiscal.issue')
            WHERE tenant_id IS NOT NULL AND is_system AND code IN ('admin', 'manager') AND NOT ('fiscal.issue' = ANY (permission_codes));
            UPDATE role SET permission_codes = array_append(permission_codes, 'sales.offline')
            WHERE 'sales.create' = ANY (permission_codes) AND NOT 'sales.offline' = ANY (permission_codes);
            UPDATE role SET permission_codes = array_append(permission_codes, 'service_orders.offline')
            WHERE 'service_orders.create' = ANY (permission_codes) AND NOT 'service_orders.offline' = ANY (permission_codes);
            UPDATE role SET permission_codes = array_append(permission_codes, 'service_order_questions.read')
            WHERE ('service_orders.create' = ANY (permission_codes) OR 'service_orders.update' = ANY (permission_codes))
              AND NOT 'service_order_questions.read' = ANY (permission_codes);
            UPDATE role SET permission_codes = permission_codes || ARRAY['service_order_questions.create', 'service_order_questions.update',
              'service_order_questions.delete', 'service_order_questions.trash', 'service_order_questions.audit']::text[]
            WHERE tenant_id IS NOT NULL AND is_system AND code IN ('admin', 'manager')
              AND NOT 'service_order_questions.create' = ANY (permission_codes);
            UPDATE role SET permission_codes = permission_codes || ARRAY['contract_templates.read', 'contract_templates.create',
              'contract_templates.update', 'contract_templates.delete', 'contract_templates.trash', 'contract_templates.audit']::text[]
            WHERE tenant_id IS NOT NULL AND is_system AND code IN ('admin', 'manager')
              AND NOT 'contract_templates.read' = ANY (permission_codes);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "service_order_answer");

        migrationBuilder.DropTable(
            name: "service_order_question");

        migrationBuilder.DropColumn(
            name: "offline_at",
            table: "service_order");
    }
}

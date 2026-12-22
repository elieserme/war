using System;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Decisao.Infrastructure.Migrations;

public partial class _20261218190000_FiscalAlertHistory : Migration
{
    /// <summary>Records alert delivery history for retry and review.</summary>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(name:"alert_record",schema:"fiscal",
            columns:table=>new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: true),
                retry_of = table.Column<Guid>(type: "uuid", nullable: true),
                recipient = table.Column<string>(type: "text", nullable: true),
                reason = table.Column<string>(type: "text", nullable: true),
                settings = table.Column<string>(type: "text", nullable: true),
                occurrences = table.Column<int>(type: "integer", nullable: false)
            },
            constraints:table=>
            {
                table.PrimaryKey("PK_alert_record",x=>new {x.tenant_id,x.company_id,x.store_id,x.id});
                table.ForeignKey(name:"FK_alert_record_store_tenant_id_company_id_store_id",
                    columns:x=>new {x.tenant_id,x.company_id,x.store_id},principalSchema:"organization",principalTable:"store",
                    principalColumns:new[]{"tenant_id","company_id","id"},onDelete:ReferentialAction.Restrict);
            });
        migrationBuilder.CreateIndex(name:"ux_alert_retry",schema:"fiscal",table:"alert_record",
            columns:new[]{"tenant_id","company_id","store_id","retry_of"},unique:true);
        migrationBuilder.Sql("""
            ALTER TABLE fiscal.alert_record ENABLE ROW LEVEL SECURITY;
            ALTER TABLE fiscal.alert_record FORCE ROW LEVEL SECURITY;
            CREATE POLICY company_scope ON fiscal.alert_record
              USING (tenant_id=nullif(current_setting('app.tenant_id',true),'')::uuid
                 AND company_id=nullif(current_setting('app.company_id',true),'')::uuid);
            """);
    }

    /// <summary>Drops the history used to distinguish previous alert attempts.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name:"alert_record",schema:"fiscal");
}

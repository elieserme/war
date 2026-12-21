using Microsoft.EntityFrameworkCore.Migrations;

namespace Decisao.Infrastructure.Migrations;

public partial class _20261218180000_FiscalAlertPreferences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(name:"alert_preferences",schema:"fiscal",table:"issuer",
            type:"jsonb",nullable:true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name:"alert_preferences",schema:"fiscal",table:"issuer");
}

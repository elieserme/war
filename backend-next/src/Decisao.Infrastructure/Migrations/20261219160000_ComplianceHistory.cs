using Microsoft.EntityFrameworkCore.Migrations;

namespace Decisao.Infrastructure.Migrations;

public partial class _20261219160000_ComplianceHistory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(name:"compliance_history",schema:"fiscal",table:"issuer",
            type:"jsonb",nullable:true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name:"compliance_history",schema:"fiscal",table:"issuer");
}

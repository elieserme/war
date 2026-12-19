using Microsoft.EntityFrameworkCore.Migrations;

namespace Decisao.Infrastructure.Migrations;

public partial class _20261219140000_ReferenceHistory : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(name:"classification_history",schema:"fiscal",table:"issuer",
            type:"jsonb",nullable:true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name:"classification_history",schema:"fiscal",table:"issuer");
}

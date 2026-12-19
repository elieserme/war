using Microsoft.EntityFrameworkCore.Migrations;

namespace Decisao.Infrastructure.Migrations;

public partial class _20261219120000_TaxReferences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(name:"classification_references",schema:"fiscal",table:"issuer",
            type:"jsonb",nullable:true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name:"classification_references",schema:"fiscal",table:"issuer");
}

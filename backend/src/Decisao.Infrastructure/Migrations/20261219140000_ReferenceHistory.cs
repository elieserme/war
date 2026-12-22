using Microsoft.EntityFrameworkCore.Migrations;

namespace Decisao.Infrastructure.Migrations;

public partial class _20261219140000_ReferenceHistory : Migration
{
    /// <summary>Retains historical observations of reference data changes.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(name:"classification_history",schema:"fiscal",table:"issuer",
            type:"jsonb",nullable:true);

    /// <summary>Discards saved reference monitoring history.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name:"classification_history",schema:"fiscal",table:"issuer");
}

using Microsoft.EntityFrameworkCore.Migrations;

namespace Decisao.Infrastructure.Migrations;

public partial class _20261219180000_SerialBatch : Migration
{
    /// <summary>Extends stock tracking to relate individual serials and batches.</summary>
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(name:"batch_code",schema:"inventory",table:"lot",
            type:"text",nullable:true);

    /// <summary>Removes the additional serial and batch tracking fields.</summary>
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name:"batch_code",schema:"inventory",table:"lot");
}

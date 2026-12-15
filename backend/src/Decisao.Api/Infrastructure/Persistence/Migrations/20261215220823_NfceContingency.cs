using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215220823_NfceContingency : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "contingency",
            table: "fiscal_document",
            type: "jsonb",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "nfce_station",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                series = table.Column<short>(type: "smallint", nullable: false),
                seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_nfce_station", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_nfce_station_series", "(series >= 1) AND (series <= 889)");
                table.ForeignKey(
                    name: "fk_nfce_station_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "uq_nfce_station_series",
            table: "nfce_station",
            columns: new[] { "tenant_id", "series" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "nfce_station");

        migrationBuilder.DropColumn(
            name: "contingency",
            table: "fiscal_document");
    }
}

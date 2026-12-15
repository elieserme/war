using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215015924_Attachments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "attachment",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                entity_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "document"),
                path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                thumb_path = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                mime_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                size_bytes = table.Column<int>(type: "integer", nullable: false),
                checksum_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                description = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                updated_by = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_attachment", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_attachment_kind", "kind in ('document', 'photo', 'other')");
                table.ForeignKey(
                    name: "fk_attachment_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_attachment_entity",
            table: "attachment",
            columns: new[] { "tenant_id", "entity_type", "entity_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "attachment");
    }
}

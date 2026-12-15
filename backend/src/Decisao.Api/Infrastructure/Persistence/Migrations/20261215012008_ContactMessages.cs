using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215012008_ContactMessages : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "contact_message",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                phone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                message = table.Column<string>(type: "text", nullable: false),
                locale = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false, defaultValue: "pt-br"),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "open"),
                ip = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: true),
                last_activity_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                replied_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                closed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                closed_by = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contact_message", x => x.id);
                table.CheckConstraint("ck_contact_message_locale", "locale in ('pt-br', 'en', 'es')");
                table.CheckConstraint("ck_contact_message_status", "status in ('open', 'replied', 'closed')");
                table.ForeignKey(
                    name: "fk_contact_message_closed_by",
                    column: x => x.closed_by,
                    principalTable: "platform_account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "contact_reply",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                contact_id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                author_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                body = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_contact_reply", x => x.id);
                table.ForeignKey(
                    name: "fk_contact_reply_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_contact_reply_contact_id",
                    column: x => x.contact_id,
                    principalTable: "contact_message",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_contact_message_closed_by",
            table: "contact_message",
            column: "closed_by");

        migrationBuilder.CreateIndex(
            name: "ix_contact_message_created_at",
            table: "contact_message",
            column: "created_at");

        migrationBuilder.CreateIndex(
            name: "ix_contact_message_status",
            table: "contact_message",
            columns: new[] { "status", "last_activity_at" });

        migrationBuilder.CreateIndex(
            name: "uq_contact_message_number",
            table: "contact_message",
            column: "number",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_contact_reply_account_id",
            table: "contact_reply",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ix_contact_reply_contact_id",
            table: "contact_reply",
            columns: new[] { "contact_id", "created_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "contact_reply");

        migrationBuilder.DropTable(
            name: "contact_message");
    }
}

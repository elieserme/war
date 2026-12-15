using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215011711_SupportTickets : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "support_ticket",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                company_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                category = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                opened_by = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                last_message_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                closed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                closed_by = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_support_ticket", x => x.id);
                table.CheckConstraint("ck_support_ticket_category", "category in ('question', 'problem', 'billing', 'suggestion')");
                table.CheckConstraint("ck_support_ticket_opened_by", "opened_by in ('user', 'operator')");
                table.CheckConstraint("ck_support_ticket_status", "status in ('waiting_support', 'waiting_user', 'closed')");
                table.ForeignKey(
                    name: "fk_support_ticket_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_support_ticket_closed_by",
                    column: x => x.closed_by,
                    principalTable: "platform_account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_support_ticket_company_id",
                    column: x => x.company_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_support_ticket_user_id",
                    column: x => x.user_id,
                    principalTable: "custom_user",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "support_message",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                ticket_id = table.Column<Guid>(type: "uuid", nullable: false),
                author = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: true),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                author_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                body = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_support_message", x => x.id);
                table.CheckConstraint("ck_support_message_author", "author in ('user', 'operator')");
                table.ForeignKey(
                    name: "fk_support_message_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
                table.ForeignKey(
                    name: "fk_support_message_ticket_id",
                    column: x => x.ticket_id,
                    principalTable: "support_ticket",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_support_message_user_id",
                    column: x => x.user_id,
                    principalTable: "custom_user",
                    principalColumn: "id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "support_attachment",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                message_id = table.Column<Guid>(type: "uuid", nullable: false),
                file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                content_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                size_bytes = table.Column<int>(type: "integer", nullable: false),
                storage_key = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_support_attachment", x => x.id);
                table.ForeignKey(
                    name: "fk_support_attachment_message_id",
                    column: x => x.message_id,
                    principalTable: "support_message",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_support_attachment_message_id",
            table: "support_attachment",
            column: "message_id");

        migrationBuilder.CreateIndex(
            name: "ix_support_message_account_id",
            table: "support_message",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ix_support_message_ticket_id",
            table: "support_message",
            columns: new[] { "ticket_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_support_message_user_id",
            table: "support_message",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "ix_support_ticket_account_id",
            table: "support_ticket",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ix_support_ticket_closed_by",
            table: "support_ticket",
            column: "closed_by");

        migrationBuilder.CreateIndex(
            name: "ix_support_ticket_company_id",
            table: "support_ticket",
            columns: new[] { "company_id", "last_message_at" });

        migrationBuilder.CreateIndex(
            name: "ix_support_ticket_status",
            table: "support_ticket",
            columns: new[] { "status", "last_message_at" });

        migrationBuilder.CreateIndex(
            name: "ix_support_ticket_user_id",
            table: "support_ticket",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "uq_support_ticket_number",
            table: "support_ticket",
            column: "number",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "support_attachment");

        migrationBuilder.DropTable(
            name: "support_message");

        migrationBuilder.DropTable(
            name: "support_ticket");
    }
}

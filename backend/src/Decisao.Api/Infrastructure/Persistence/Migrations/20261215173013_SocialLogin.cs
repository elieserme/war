using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215173013_SocialLogin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "social_login_disabled_at",
            table: "custom_user",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "social_login_disabled_by",
            table: "custom_user",
            type: "character varying(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "user_identity",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                subject = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                last_used_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_user_identity", x => x.id);
                table.CheckConstraint("ck_user_identity_provider", "provider in ('google', 'apple')");
                table.ForeignKey(
                    name: "fk_user_identity_user_id",
                    column: x => x.user_id,
                    principalTable: "custom_user",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_custom_user_social_login_disabled_by",
            table: "custom_user",
            sql: "social_login_disabled_by in ('owner', 'platform')");

        migrationBuilder.CreateIndex(
            name: "uq_user_identity_provider_subject",
            table: "user_identity",
            columns: new[] { "provider", "subject" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_user_identity_user_id_provider",
            table: "user_identity",
            columns: new[] { "user_id", "provider" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "user_identity");

        migrationBuilder.DropCheckConstraint(
            name: "ck_custom_user_social_login_disabled_by",
            table: "custom_user");

        migrationBuilder.DropColumn(
            name: "social_login_disabled_at",
            table: "custom_user");

        migrationBuilder.DropColumn(
            name: "social_login_disabled_by",
            table: "custom_user");
    }
}

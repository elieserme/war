using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215015420_PlatformPartners : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "partner_id",
            table: "subscription",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "partner_since",
            table: "subscription",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "platform_partner",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "other"),
                name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                document = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: true),
                email = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                referral_code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                commission_percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false, defaultValue: 0m),
                commission_months = table.Column<int>(type: "integer", nullable: true),
                pix_key = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "active"),
                notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_platform_partner", x => x.id);
                table.CheckConstraint("ck_platform_partner_commission_months", "commission_months is null or commission_months > 0");
                table.CheckConstraint("ck_platform_partner_commission_percent", "commission_percent >= 0 and commission_percent <= 100");
                table.CheckConstraint("ck_platform_partner_kind", "kind in ('consultant', 'accountant', 'other')");
                table.CheckConstraint("ck_platform_partner_status", "status in ('active', 'inactive')");
            });

        migrationBuilder.CreateTable(
            name: "partner_payout",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                paid_at = table.Column<DateOnly>(type: "date", nullable: false),
                method = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                reference = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                account_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_payout", x => x.id);
                table.CheckConstraint("ck_partner_payout_amount", "amount > 0");
                table.ForeignKey(
                    name: "fk_partner_payout_account_id",
                    column: x => x.account_id,
                    principalTable: "platform_account",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_partner_payout_partner_id",
                    column: x => x.partner_id,
                    principalTable: "platform_partner",
                    principalColumn: "id");
            });

        migrationBuilder.CreateTable(
            name: "partner_commission",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                partner_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                company_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                @base = table.Column<decimal>(name: "base", type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                percent = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                payout_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_partner_commission", x => x.id);
                table.CheckConstraint("ck_partner_commission_amount", "amount <> 0");
                table.ForeignKey(
                    name: "fk_partner_commission_invoice_id",
                    column: x => x.invoice_id,
                    principalTable: "invoice",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_partner_commission_partner_id",
                    column: x => x.partner_id,
                    principalTable: "platform_partner",
                    principalColumn: "id");
                table.ForeignKey(
                    name: "fk_partner_commission_payout_id",
                    column: x => x.payout_id,
                    principalTable: "partner_payout",
                    principalColumn: "id");
            });

        migrationBuilder.CreateIndex(
            name: "ix_subscription_partner_id",
            table: "subscription",
            column: "partner_id");

        migrationBuilder.CreateIndex(
            name: "ix_platform_account_partner_id",
            table: "platform_account",
            column: "partner_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_platform_account_partner",
            table: "platform_account",
            sql: "((role)::text = 'partner'::text) = (partner_id IS NOT NULL)");

        migrationBuilder.CreateIndex(
            name: "ix_partner_commission_invoice_id",
            table: "partner_commission",
            column: "invoice_id");

        migrationBuilder.CreateIndex(
            name: "ix_partner_commission_partner_id",
            table: "partner_commission",
            columns: new[] { "partner_id", "payout_id" });

        migrationBuilder.CreateIndex(
            name: "ix_partner_commission_payout_id",
            table: "partner_commission",
            column: "payout_id");

        migrationBuilder.CreateIndex(
            name: "uq_partner_commission_invoice",
            table: "partner_commission",
            column: "invoice_id",
            unique: true,
            filter: "amount > 0");

        migrationBuilder.CreateIndex(
            name: "ix_partner_payout_account_id",
            table: "partner_payout",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "ix_partner_payout_partner_id",
            table: "partner_payout",
            column: "partner_id");

        migrationBuilder.CreateIndex(
            name: "uq_platform_partner_referral_code",
            table: "platform_partner",
            column: "referral_code",
            unique: true);

        migrationBuilder.AddForeignKey(
            name: "fk_platform_account_partner_id",
            table: "platform_account",
            column: "partner_id",
            principalTable: "platform_partner",
            principalColumn: "id");

        migrationBuilder.AddForeignKey(
            name: "fk_subscription_partner_id",
            table: "subscription",
            column: "partner_id",
            principalTable: "platform_partner",
            principalColumn: "id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "fk_platform_account_partner_id",
            table: "platform_account");

        migrationBuilder.DropForeignKey(
            name: "fk_subscription_partner_id",
            table: "subscription");

        migrationBuilder.DropTable(
            name: "partner_commission");

        migrationBuilder.DropTable(
            name: "partner_payout");

        migrationBuilder.DropTable(
            name: "platform_partner");

        migrationBuilder.DropIndex(
            name: "ix_subscription_partner_id",
            table: "subscription");

        migrationBuilder.DropIndex(
            name: "ix_platform_account_partner_id",
            table: "platform_account");

        migrationBuilder.DropCheckConstraint(
            name: "ck_platform_account_partner",
            table: "platform_account");

        migrationBuilder.DropColumn(
            name: "partner_id",
            table: "subscription");

        migrationBuilder.DropColumn(
            name: "partner_since",
            table: "subscription");
    }
}

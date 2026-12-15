using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215213121_Nfce : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "uq_fiscal_document_number",
            table: "fiscal_document");

        migrationBuilder.DropCheckConstraint(
            name: "ck_fiscal_document_kind",
            table: "fiscal_document");

        migrationBuilder.AddColumn<int>(
            name: "nfce_csc_id",
            table: "fiscal_settings",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "nfce_csc_sealed",
            table: "fiscal_settings",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "nfce_enabled",
            table: "fiscal_settings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "nfce_environment",
            table: "fiscal_settings",
            type: "character varying(20)",
            maxLength: 20,
            nullable: false,
            defaultValue: "homologacao");

        migrationBuilder.AddColumn<int>(
            name: "nfce_next_number_homologacao",
            table: "fiscal_settings",
            type: "integer",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<int>(
            name: "nfce_next_number_producao",
            table: "fiscal_settings",
            type: "integer",
            nullable: false,
            defaultValue: 1);

        migrationBuilder.AddColumn<short>(
            name: "nfce_series",
            table: "fiscal_settings",
            type: "smallint",
            nullable: false,
            defaultValue: (short)1);

        migrationBuilder.AddColumn<short>(
            name: "model",
            table: "fiscal_event",
            type: "smallint",
            nullable: false,
            defaultValue: (short)55);

        migrationBuilder.AddColumn<string>(
            name: "consult_url",
            table: "fiscal_document",
            type: "character varying(255)",
            maxLength: 255,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "qr_code",
            table: "fiscal_document",
            type: "character varying(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_fiscal_settings_nfce_environment",
            table: "fiscal_settings",
            sql: "(nfce_environment)::text = ANY (ARRAY['homologacao'::text, 'producao'::text])");

        migrationBuilder.AddCheckConstraint(
            name: "ck_fiscal_event_model",
            table: "fiscal_event",
            sql: "model = ANY (ARRAY[55, 65])");

        migrationBuilder.CreateIndex(
            name: "uq_fiscal_document_number",
            table: "fiscal_document",
            columns: new[] { "tenant_id", "kind", "environment", "series", "number" },
            unique: true,
            filter: "((kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text])) AND ((status)::text <> ALL (ARRAY['rejected'::text, 'error'::text]))");

        migrationBuilder.AddCheckConstraint(
            name: "ck_fiscal_document_kind",
            table: "fiscal_document",
            sql: "(kind)::text = ANY (ARRAY['nfe'::text, 'nfce'::text, 'nfse'::text])");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_fiscal_settings_nfce_environment",
            table: "fiscal_settings");

        migrationBuilder.DropCheckConstraint(
            name: "ck_fiscal_event_model",
            table: "fiscal_event");

        migrationBuilder.DropIndex(
            name: "uq_fiscal_document_number",
            table: "fiscal_document");

        migrationBuilder.DropCheckConstraint(
            name: "ck_fiscal_document_kind",
            table: "fiscal_document");

        migrationBuilder.DropColumn(
            name: "nfce_csc_id",
            table: "fiscal_settings");

        migrationBuilder.DropColumn(
            name: "nfce_csc_sealed",
            table: "fiscal_settings");

        migrationBuilder.DropColumn(
            name: "nfce_enabled",
            table: "fiscal_settings");

        migrationBuilder.DropColumn(
            name: "nfce_environment",
            table: "fiscal_settings");

        migrationBuilder.DropColumn(
            name: "nfce_next_number_homologacao",
            table: "fiscal_settings");

        migrationBuilder.DropColumn(
            name: "nfce_next_number_producao",
            table: "fiscal_settings");

        migrationBuilder.DropColumn(
            name: "nfce_series",
            table: "fiscal_settings");

        migrationBuilder.DropColumn(
            name: "model",
            table: "fiscal_event");

        migrationBuilder.DropColumn(
            name: "consult_url",
            table: "fiscal_document");

        migrationBuilder.DropColumn(
            name: "qr_code",
            table: "fiscal_document");

        migrationBuilder.CreateIndex(
            name: "uq_fiscal_document_number",
            table: "fiscal_document",
            columns: new[] { "tenant_id", "environment", "series", "number" },
            unique: true,
            filter: "((kind)::text = 'nfe'::text) AND ((status)::text <> ALL (ARRAY['rejected'::text, 'error'::text]))");

        migrationBuilder.AddCheckConstraint(
            name: "ck_fiscal_document_kind",
            table: "fiscal_document",
            sql: "(kind)::text = ANY (ARRAY['nfe'::text, 'nfse'::text])");
    }
}

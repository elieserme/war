using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223133518_CentralNfceRequest : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_nfce_contingency",
            table: "nfce_contingency");

        migrationBuilder.AlterColumn<Guid>(
            name: "terminal_id",
            table: "nfce_contingency",
            type: "uuid",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uuid");

        migrationBuilder.AlterColumn<string>(
            name: "digest",
            table: "nfce_contingency",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "character varying(64)",
            oldMaxLength: 64);

        migrationBuilder.AddCheckConstraint(
            name: "ck_nfce_contingency",
            table: "nfce_contingency",
            sql: "number between 1 and 999999999 and ((terminal_id is null and digest is null)\n    or (terminal_id is not null and digest is not null and digest ~ '^[0-9A-F]{64}$'))\nand request_hash ~ '^[0-9A-F]{64}$' and octet_length(body) > 28");

        migrationBuilder.Sql("""
            DROP TRIGGER audit_nfce_contingency ON public.nfce_contingency;
            CREATE TRIGGER audit_nfce_contingency AFTER INSERT OR UPDATE ON public.nfce_contingency
              FOR EACH ROW WHEN (NEW.terminal_id IS NOT NULL) EXECUTE FUNCTION public.core_audit_write('NfceContingency');
            CREATE TRIGGER audit_nfce_request AFTER INSERT OR UPDATE ON public.nfce_contingency
              FOR EACH ROW WHEN (NEW.terminal_id IS NULL) EXECUTE FUNCTION public.core_audit_write('NfceRequest');
            CREATE TRIGGER audit_nfce_contingency_delete AFTER DELETE ON public.nfce_contingency
              FOR EACH ROW WHEN (OLD.terminal_id IS NOT NULL) EXECUTE FUNCTION public.core_audit_write('NfceContingency');
            CREATE TRIGGER audit_nfce_request_delete AFTER DELETE ON public.nfce_contingency
              FOR EACH ROW WHEN (OLD.terminal_id IS NULL) EXECUTE FUNCTION public.core_audit_write('NfceRequest');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_nfce_contingency",
            table: "nfce_contingency");

        migrationBuilder.AlterColumn<Guid>(
            name: "terminal_id",
            table: "nfce_contingency",
            type: "uuid",
            nullable: false,
            oldClrType: typeof(Guid),
            oldType: "uuid",
            oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "digest",
            table: "nfce_contingency",
            type: "character varying(64)",
            maxLength: 64,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(64)",
            oldMaxLength: 64,
            oldNullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_nfce_contingency",
            table: "nfce_contingency",
            sql: "number between 1 and 999999999 and digest ~ '^[0-9A-F]{64}$'\nand request_hash ~ '^[0-9A-F]{64}$' and octet_length(body) > 28");

        migrationBuilder.Sql("""
            DROP TRIGGER audit_nfce_request_delete ON public.nfce_contingency;
            DROP TRIGGER audit_nfce_contingency_delete ON public.nfce_contingency;
            DROP TRIGGER audit_nfce_request ON public.nfce_contingency;
            DROP TRIGGER audit_nfce_contingency ON public.nfce_contingency;
            CREATE TRIGGER audit_nfce_contingency AFTER INSERT OR UPDATE OR DELETE ON public.nfce_contingency
              FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('NfceContingency');
            """);
    }
}

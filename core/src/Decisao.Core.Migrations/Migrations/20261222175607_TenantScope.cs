using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261222175607_TenantScope : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE FUNCTION public.core_bind_company() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, public AS $$
            DECLARE owner_id uuid;
            BEGIN
                CASE TG_TABLE_NAME
                    WHEN 'support_message' THEN
                        SELECT tenant_id INTO owner_id FROM public.support_ticket WHERE id = NEW.ticket_id;
                    WHEN 'support_attachment' THEN
                        SELECT tenant_id INTO owner_id FROM public.support_message WHERE id = NEW.message_id;
                    WHEN 'invoice_refund' THEN
                        SELECT tenant_id INTO owner_id FROM public.invoice WHERE id = NEW.invoice_id;
                    ELSE
                        SELECT tenant_id INTO owner_id FROM public.company WHERE id = NEW.company_id;
                END CASE;
                IF owner_id IS NULL OR (NEW.tenant_id IS NOT NULL AND NEW.tenant_id <> owner_id) THEN
                    RAISE EXCEPTION 'Invalid company scope' USING ERRCODE = '23503';
                END IF;
                NEW.tenant_id := owner_id;
                RETURN NEW;
            END $$;
            """);

        foreach (var (table, parent, column) in new (string, string, string)[]
        {
            ("user_company", "company", "company_id"),
            ("invitation", "company", "company_id"),
            ("refresh_token", "company", "company_id"),
            ("subscription", "company", "company_id"),
            ("company_credit", "company", "company_id"),
            ("partner_commission", "company", "company_id"),
            ("invoice", "company", "company_id"),
            ("invoice_refund", "invoice", "invoice_id"),
            ("support_ticket", "company", "company_id"),
            ("support_message", "support_ticket", "ticket_id"),
            ("support_attachment", "support_message", "message_id")
        })
        {
            migrationBuilder.AddColumn<Guid>("tenant_id", table, type: "uuid", nullable: true);
            migrationBuilder.Sql($"""
                UPDATE public.{table} target SET tenant_id = owner.tenant_id
                FROM public.{parent} owner WHERE owner.id = target.{column};
                ALTER TABLE public.{table} ALTER COLUMN tenant_id SET NOT NULL;
                CREATE TRIGGER bind_company BEFORE INSERT OR UPDATE OF tenant_id, {column} ON public.{table}
                    FOR EACH ROW EXECUTE FUNCTION public.core_bind_company();
                """);
        }

        migrationBuilder.Sql("""
            CREATE FUNCTION public.core_guard_scope() RETURNS trigger
            LANGUAGE plpgsql AS $$
            DECLARE scope uuid := nullif(current_setting('core.tenant_id', true), '')::uuid;
            BEGIN
                IF (TG_OP <> 'INSERT' AND scope IS NOT NULL AND OLD.tenant_id <> scope)
                   OR (TG_OP <> 'DELETE' AND scope IS NOT NULL AND NEW.tenant_id <> scope)
                   OR (TG_OP = 'UPDATE' AND NEW.tenant_id <> OLD.tenant_id) THEN
                    RAISE EXCEPTION 'Invalid tenant scope' USING ERRCODE = '23514';
                END IF;
                IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                RETURN NEW;
            END $$;
            DO $$
            DECLARE item text;
            BEGIN
                FOR item IN SELECT table_name FROM information_schema.columns
                    WHERE table_schema = 'public' AND column_name = 'tenant_id' AND data_type = 'uuid'
                LOOP
                    EXECUTE format('CREATE TRIGGER guard_scope BEFORE INSERT OR UPDATE OR DELETE ON public.%I
                                    FOR EACH ROW EXECUTE FUNCTION public.core_guard_scope()', item);
                END LOOP;
            END $$;
            """);

        migrationBuilder.CreateIndex(
            name: "ix_user_company_scope",
            table: "user_company",
            columns: new[] { "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "ix_support_ticket_scope",
            table: "support_ticket",
            columns: new[] { "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "ix_support_message_scope",
            table: "support_message",
            columns: new[] { "tenant_id", "ticket_id" });

        migrationBuilder.CreateIndex(
            name: "ix_support_attachment_scope",
            table: "support_attachment",
            columns: new[] { "tenant_id", "message_id" });

        migrationBuilder.CreateIndex(
            name: "ix_subscription_scope",
            table: "subscription",
            columns: new[] { "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "ix_refresh_token_scope",
            table: "refresh_token",
            columns: new[] { "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "ix_partner_commission_scope",
            table: "partner_commission",
            columns: new[] { "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "ix_invoice_refund_scope",
            table: "invoice_refund",
            columns: new[] { "tenant_id", "invoice_id" });

        migrationBuilder.CreateIndex(
            name: "ix_invoice_scope",
            table: "invoice",
            columns: new[] { "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "ix_invitation_scope",
            table: "invitation",
            columns: new[] { "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "ix_company_credit_scope",
            table: "company_credit",
            columns: new[] { "tenant_id", "company_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP FUNCTION public.core_guard_scope() CASCADE;
            DROP FUNCTION public.core_bind_company() CASCADE;
            """);

        migrationBuilder.DropIndex(
            name: "ix_user_company_scope",
            table: "user_company");

        migrationBuilder.DropIndex(
            name: "ix_support_ticket_scope",
            table: "support_ticket");

        migrationBuilder.DropIndex(
            name: "ix_support_message_scope",
            table: "support_message");

        migrationBuilder.DropIndex(
            name: "ix_support_attachment_scope",
            table: "support_attachment");

        migrationBuilder.DropIndex(
            name: "ix_subscription_scope",
            table: "subscription");

        migrationBuilder.DropIndex(
            name: "ix_refresh_token_scope",
            table: "refresh_token");

        migrationBuilder.DropIndex(
            name: "ix_partner_commission_scope",
            table: "partner_commission");

        migrationBuilder.DropIndex(
            name: "ix_invoice_refund_scope",
            table: "invoice_refund");

        migrationBuilder.DropIndex(
            name: "ix_invoice_scope",
            table: "invoice");

        migrationBuilder.DropIndex(
            name: "ix_invitation_scope",
            table: "invitation");

        migrationBuilder.DropIndex(
            name: "ix_company_credit_scope",
            table: "company_credit");

        migrationBuilder.DropColumn(
            name: "tenant_id",
            table: "user_company");

        migrationBuilder.DropColumn(
            name: "tenant_id",
            table: "support_ticket");

        migrationBuilder.DropColumn(
            name: "tenant_id",
            table: "support_message");

        migrationBuilder.DropColumn(
            name: "tenant_id",
            table: "support_attachment");

        migrationBuilder.DropColumn(
            name: "tenant_id",
            table: "subscription");

        migrationBuilder.DropColumn(
            name: "tenant_id",
            table: "refresh_token");

        migrationBuilder.DropColumn(
            name: "tenant_id",
            table: "partner_commission");

        migrationBuilder.DropColumn(
            name: "tenant_id",
            table: "invoice_refund");

        migrationBuilder.DropColumn(
            name: "tenant_id",
            table: "invoice");

        migrationBuilder.DropColumn(
            name: "tenant_id",
            table: "invitation");

        migrationBuilder.DropColumn(
            name: "tenant_id",
            table: "company_credit");
    }
}

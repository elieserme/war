using Microsoft.EntityFrameworkCore.Migrations;

namespace Decisao.Core.Migrations.Migrations;

public partial class _20261222183540_CompanyScope : Migration
{
    private static readonly string[] Tables =
    [
        "attachment",
        "audit_logs",
        "audit_record",
        "audit_revision",
        "brand",
        "brand_model",
        "cash_session",
        "color",
        "company_credit",
        "contract_template",
        "cost_center",
        "document_sequence",
        "financial_account",
        "financial_category",
        "financial_installment",
        "financial_title",
        "financial_transaction",
        "financial_transfer",
        "fiscal_document",
        "fiscal_event",
        "fiscal_settings",
        "inventory_count",
        "inventory_count_item",
        "invitation",
        "invoice",
        "invoice_refund",
        "membership",
        "membership_role",
        "membership_store",
        "nfce_station",
        "partner",
        "partner_address",
        "partner_commission",
        "partner_contact",
        "payment_method",
        "payment_term",
        "product",
        "product_category",
        "product_image",
        "purchase_order",
        "purchase_order_item",
        "purchase_receipt",
        "purchase_receipt_item",
        "refresh_token",
        "role",
        "sales_order",
        "sales_order_item",
        "sales_order_payment",
        "service_order",
        "service_order_answer",
        "service_order_equipment",
        "service_order_item",
        "service_order_payment",
        "service_order_question",
        "service_order_status_history",
        "stock_balance",
        "stock_lot",
        "stock_lot_balance",
        "stock_movement",
        "stock_movement_lot",
        "stock_transfer",
        "stock_transfer_item",
        "store",
        "subscription",
        "support_attachment",
        "support_message",
        "support_ticket",
        "sync_device",
        "unit",
        "user_company",
        "warehouse"
    ];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE public.tenant (
                id uuid CONSTRAINT pk_tenant PRIMARY KEY,
                billing_company_id varchar(14) NOT NULL
            );
            CREATE UNIQUE INDEX uq_tenant_billing_company ON public.tenant(billing_company_id);
            INSERT INTO public.tenant(id, billing_company_id) SELECT tenant_id, id FROM public.company;
            ALTER TABLE public.company RENAME COLUMN tenant_id TO company_uuid;
            ALTER TABLE public.company ADD COLUMN tenant_id uuid;
            ALTER TABLE public.company DISABLE TRIGGER USER;
            UPDATE public.company SET tenant_id = company_uuid;
            ALTER TABLE public.company ENABLE TRIGGER USER;
            ALTER TABLE public.company ALTER COLUMN tenant_id SET NOT NULL,
                ADD CONSTRAINT ak_company_scope UNIQUE(tenant_id, company_uuid),
                ADD CONSTRAINT fk_company_tenant FOREIGN KEY(tenant_id) REFERENCES public.tenant(id) ON DELETE RESTRICT;
            ALTER TABLE public.tenant ADD CONSTRAINT fk_tenant_billing_company FOREIGN KEY(billing_company_id)
                REFERENCES public.company(id) DEFERRABLE INITIALLY DEFERRED;
            CREATE FUNCTION public.core_company(company_key text) RETURNS uuid
            LANGUAGE sql STABLE STRICT PARALLEL SAFE AS $$
                SELECT company_uuid FROM public.company WHERE id = company_key AND deleted_at IS NULL
            $$;
            CREATE FUNCTION public.core_new_tenant() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.tenant_id IS NULL THEN
                    NEW.tenant_id := uuidv7();
                    INSERT INTO public.tenant(id, billing_company_id) VALUES (NEW.tenant_id, NEW.id);
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER create_tenant BEFORE INSERT ON public.company
                FOR EACH ROW EXECUTE FUNCTION public.core_new_tenant();
            """);

        foreach (var table in Tables)
        {
            // Renaming preserves the existing company-local foreign keys, document numbers and offline IDs.
            migrationBuilder.Sql($"""
                ALTER TABLE public.{table} RENAME COLUMN tenant_id TO company_uuid;
                ALTER TABLE public.{table} ADD COLUMN tenant_id uuid;
                ALTER TABLE public.{table} DISABLE TRIGGER USER;
                UPDATE public.{table} SET tenant_id = company_uuid;
                ALTER TABLE public.{table} ENABLE TRIGGER USER;
                ALTER TABLE public.{table} ALTER COLUMN tenant_id SET NOT NULL,
                    ADD CONSTRAINT fk_{table}_tenant_company FOREIGN KEY(tenant_id, company_uuid)
                        REFERENCES public.company(tenant_id, company_uuid);
                CREATE INDEX ix_{table}_tenant_company ON public.{table}(tenant_id, company_uuid);
                DO $view$
                DECLARE columns text;
                BEGIN
                    IF to_regclass('public.active_{table}') IS NOT NULL THEN
                        ALTER VIEW public.active_{table} RENAME COLUMN tenant_id TO company_uuid;
                        SELECT string_agg(quote_ident(attname), ', ' ORDER BY attnum) INTO columns
                        FROM pg_attribute WHERE attrelid = 'public.{table}'::regclass AND attnum > 0 AND NOT attisdropped;
                        EXECUTE format('CREATE OR REPLACE VIEW public.active_{table} WITH (security_invoker=true)
                            AS SELECT %s FROM public.{table} WHERE deleted_at IS NULL', columns);
                    END IF;
                END $view$;
                """);
        }

        InstallCompanyFunctions(migrationBuilder);
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION public.core_guard_scope() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, public AS $$
            DECLARE
                scope uuid := nullif(current_setting('core.tenant_id', true), '')::uuid;
                branch uuid := nullif(current_setting('core.company_uuid', true), '')::uuid;
                expected uuid;
            BEGIN
                IF TG_OP = 'INSERT' AND TG_TABLE_NAME <> 'company' THEN
                    SELECT tenant_id INTO expected FROM public.company WHERE company_uuid = NEW.company_uuid;
                    IF expected IS NULL OR (NEW.tenant_id IS NOT NULL AND NEW.tenant_id <> expected) THEN
                        RAISE EXCEPTION 'Invalid company reference' USING ERRCODE = '23503';
                    END IF;
                    NEW.tenant_id := expected;
                END IF;
                IF TG_OP = 'UPDATE' AND (OLD.tenant_id, OLD.company_uuid) IS DISTINCT FROM (NEW.tenant_id, NEW.company_uuid) THEN
                    RAISE EXCEPTION 'Cannot change company scope' USING ERRCODE = '23514';
                END IF;
                IF TG_OP = 'DELETE' THEN
                    IF (scope IS NOT NULL AND OLD.tenant_id <> scope) OR (branch IS NOT NULL AND OLD.company_uuid <> branch) THEN
                        RAISE EXCEPTION 'Invalid company scope' USING ERRCODE = '23514';
                    END IF;
                    RETURN OLD;
                END IF;
                IF (scope IS NOT NULL AND NEW.tenant_id <> scope) OR (branch IS NOT NULL AND NEW.company_uuid <> branch) THEN
                    RAISE EXCEPTION 'Invalid company scope' USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Restore a pre-migration backup to avoid merging independent company histories.");
}

using Microsoft.EntityFrameworkCore.Migrations;

namespace Decisao.Core.Migrations.Migrations;

public partial class _20261222180557_LogicalRecovery
{
    private static readonly string[] ActiveTables =
    [
        "attachment",
        "brand",
        "brand_model",
        "color",
        "contract_template",
        "cost_center",
        "financial_account",
        "financial_category",
        "financial_installment",
        "financial_title",
        "financial_transfer",
        "inventory_count",
        "inventory_count_item",
        "partner",
        "partner_address",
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
        "stock_transfer",
        "stock_transfer_item",
        "store",
        "unit",
        "warehouse"
    ];

    private static void AddRecovery(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE public.financial_installment
                DROP CONSTRAINT uq_financial_installment_title_id_number,
                ADD COLUMN active_installment_number smallint GENERATED ALWAYS AS
                    (CASE WHEN deleted_at IS NULL THEN installment_number END) STORED,
                ADD CONSTRAINT uq_financial_installment_title_id_number
                    UNIQUE (tenant_id, title_id, active_installment_number) DEFERRABLE INITIALLY DEFERRED;

            CREATE FUNCTION public.core_live_parent() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, public AS $$
            DECLARE alive boolean;
            BEGIN
                EXECUTE format('SELECT true FROM public.%I
                    WHERE tenant_id = $1 AND id = $2 AND deleted_at IS NULL FOR KEY SHARE', TG_ARGV[0])
                    INTO alive USING NEW.tenant_id, (to_jsonb(NEW)->>TG_ARGV[1])::uuid;
                IF alive IS NOT TRUE THEN
                    RAISE EXCEPTION 'Inactive reference on %.%', TG_TABLE_NAME, TG_ARGV[1] USING ERRCODE = '23503';
                END IF;
                RETURN NEW;
            END $$;

            CREATE FUNCTION public.core_live_children() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, public AS $$
            DECLARE used boolean;
            BEGIN
                IF NEW.deleted_at IS NOT NULL THEN
                    EXECUTE format('SELECT id FROM public.%I WHERE tenant_id = $1 AND id = $2 FOR UPDATE',
                        TG_TABLE_NAME) USING NEW.tenant_id, NEW.id;
                END IF;
                IF TG_ARGV[2] = 'cascade' THEN
                    EXECUTE format('UPDATE public.%I SET deleted_at = $1 %s
                        WHERE tenant_id = $2 AND %I = $3 AND deleted_at IS NOT DISTINCT FROM $4',
                        TG_ARGV[0], CASE WHEN TG_ARGV[0] = 'warehouse'
                            THEN ', updated_at = now(), updated_by = $5' ELSE '' END, TG_ARGV[1])
                        USING NEW.deleted_at, NEW.tenant_id, NEW.id, OLD.deleted_at, NEW.updated_by;
                ELSIF NEW.deleted_at IS NOT NULL THEN
                    EXECUTE format('SELECT true FROM public.%I
                        WHERE tenant_id = $1 AND %I = $2 AND deleted_at IS NULL LIMIT 1 FOR SHARE',
                        TG_ARGV[0], TG_ARGV[1]) INTO used USING NEW.tenant_id, NEW.id;
                    IF used THEN
                        RAISE EXCEPTION 'Active reference on %.%', TG_ARGV[0], TG_ARGV[1] USING ERRCODE = '23503';
                    END IF;
                END IF;
                RETURN NULL;
            END $$;
            """);

        foreach (var table in ActiveTables)
            migrationBuilder.Sql($"""
                DO $view$
                DECLARE columns text;
                BEGIN
                    SELECT string_agg(quote_ident(attname), ', ' ORDER BY attnum) INTO columns
                    FROM pg_attribute WHERE attrelid = 'public.{table}'::regclass AND attnum > 0 AND NOT attisdropped;
                    EXECUTE format('CREATE VIEW public.active_{table} WITH (security_invoker=true)
                        AS SELECT %s FROM public.{table} WHERE deleted_at IS NULL', columns);
                END $view$;
                """);

        foreach (var (child, parent, key, rule) in new[]
        {
            ("brand_model", "brand", "brand_id", "cascade"),
            ("cash_session", "financial_account", "financial_account_id", "restrict"),
            ("cash_session", "store", "store_id", "restrict"),
            ("financial_account", "store", "store_id", "restrict"),
            ("financial_category", "financial_category", "parent_id", "restrict"),
            ("financial_installment", "financial_title", "title_id", "cascade"),
            ("financial_installment", "payment_method", "payment_method_id", "restrict"),
            ("financial_title", "cost_center", "cost_center_id", "restrict"),
            ("financial_title", "financial_category", "category_id", "restrict"),
            ("financial_title", "partner", "partner_id", "restrict"),
            ("financial_title", "store", "store_id", "restrict"),
            ("financial_transaction", "cost_center", "cost_center_id", "restrict"),
            ("financial_transaction", "financial_account", "account_id", "restrict"),
            ("financial_transaction", "financial_category", "category_id", "restrict"),
            ("financial_transaction", "partner", "partner_id", "restrict"),
            ("financial_transfer", "financial_account", "from_account_id", "restrict"),
            ("financial_transfer", "financial_account", "to_account_id", "restrict"),
            ("inventory_count", "product_category", "category_id", "restrict"),
            ("inventory_count", "warehouse", "warehouse_id", "restrict"),
            ("inventory_count_item", "inventory_count", "inventory_count_id", "cascade"),
            ("inventory_count_item", "product", "product_id", "restrict"),
            ("membership", "store", "default_store_id", "restrict"),
            ("membership_role", "role", "role_id", "restrict"),
            ("membership_store", "store", "store_id", "restrict"),
            ("partner", "payment_term", "default_payment_term_id", "restrict"),
            ("partner_address", "partner", "partner_id", "cascade"),
            ("partner_contact", "partner", "partner_id", "cascade"),
            ("payment_method", "financial_account", "financial_account_id", "restrict"),
            ("product", "brand", "brand_id", "restrict"),
            ("product", "product_category", "category_id", "restrict"),
            ("product", "unit", "unit_id", "restrict"),
            ("product_category", "product_category", "parent_id", "restrict"),
            ("product_image", "product", "product_id", "restrict"),
            ("purchase_order", "partner", "supplier_id", "restrict"),
            ("purchase_order", "payment_term", "payment_term_id", "restrict"),
            ("purchase_order", "store", "store_id", "restrict"),
            ("purchase_order", "warehouse", "warehouse_id", "restrict"),
            ("purchase_order_item", "product", "product_id", "restrict"),
            ("purchase_order_item", "purchase_order", "purchase_order_id", "cascade"),
            ("purchase_receipt", "financial_category", "financial_category_id", "restrict"),
            ("purchase_receipt", "partner", "supplier_id", "restrict"),
            ("purchase_receipt", "payment_term", "payment_term_id", "restrict"),
            ("purchase_receipt", "purchase_order", "purchase_order_id", "restrict"),
            ("purchase_receipt", "warehouse", "warehouse_id", "restrict"),
            ("purchase_receipt_item", "product", "product_id", "restrict"),
            ("purchase_receipt_item", "purchase_receipt", "receipt_id", "cascade"),
            ("sales_order", "partner", "customer_id", "restrict"),
            ("sales_order", "payment_term", "payment_term_id", "restrict"),
            ("sales_order", "store", "store_id", "restrict"),
            ("sales_order", "warehouse", "warehouse_id", "restrict"),
            ("sales_order_item", "product", "product_id", "restrict"),
            ("sales_order_item", "sales_order", "sales_order_id", "cascade"),
            ("sales_order_payment", "payment_method", "payment_method_id", "restrict"),
            ("sales_order_payment", "sales_order", "sales_order_id", "cascade"),
            ("service_order", "partner", "customer_id", "restrict"),
            ("service_order", "payment_term", "payment_term_id", "restrict"),
            ("service_order", "sales_order", "sales_order_id", "restrict"),
            ("service_order", "store", "store_id", "restrict"),
            ("service_order", "warehouse", "warehouse_id", "restrict"),
            ("service_order_answer", "service_order", "service_order_id", "cascade"),
            ("service_order_answer", "service_order_question", "question_id", "restrict"),
            ("service_order_equipment", "service_order", "service_order_id", "cascade"),
            ("service_order_item", "product", "product_id", "restrict"),
            ("service_order_item", "service_order", "service_order_id", "cascade"),
            ("service_order_payment", "payment_method", "payment_method_id", "restrict"),
            ("service_order_payment", "service_order", "service_order_id", "cascade"),
            ("service_order_status_history", "service_order", "service_order_id", "cascade"),
            ("stock_balance", "product", "product_id", "restrict"),
            ("stock_balance", "warehouse", "warehouse_id", "restrict"),
            ("stock_lot", "product", "product_id", "restrict"),
            ("stock_lot_balance", "product", "product_id", "restrict"),
            ("stock_lot_balance", "warehouse", "warehouse_id", "restrict"),
            ("stock_movement", "product", "product_id", "restrict"),
            ("stock_movement", "warehouse", "warehouse_id", "restrict"),
            ("stock_transfer", "warehouse", "from_warehouse_id", "restrict"),
            ("stock_transfer", "warehouse", "to_warehouse_id", "restrict"),
            ("stock_transfer_item", "product", "product_id", "restrict"),
            ("stock_transfer_item", "stock_transfer", "transfer_id", "cascade"),
            ("warehouse", "store", "store_id", "cascade")
        })
            migrationBuilder.Sql($"""
                CREATE TRIGGER live_{key} AFTER INSERT OR UPDATE OF {key}, deleted_at ON public.{child}
                    FOR EACH ROW WHEN (NEW.deleted_at IS NULL AND NEW.{key} IS NOT NULL)
                    EXECUTE FUNCTION public.core_live_parent('{parent}', '{key}');
                CREATE TRIGGER dependent_{child}_{key} AFTER UPDATE OF deleted_at ON public.{parent}
                    FOR EACH ROW WHEN (OLD.deleted_at IS DISTINCT FROM NEW.deleted_at)
                    EXECUTE FUNCTION public.core_live_children('{child}', '{key}', '{rule}');
                """);
    }

    private static void DropRecovery(MigrationBuilder migrationBuilder)
    {
        foreach (var table in ActiveTables)
            migrationBuilder.Sql($"DROP VIEW public.active_{table};");
        migrationBuilder.Sql("""
            DROP FUNCTION public.core_live_children() CASCADE;
            DROP FUNCTION public.core_live_parent() CASCADE;
            ALTER TABLE public.financial_installment
                DROP CONSTRAINT uq_financial_installment_title_id_number,
                DROP COLUMN active_installment_number,
                ADD CONSTRAINT uq_financial_installment_title_id_number
                    UNIQUE (tenant_id, title_id, installment_number) DEFERRABLE INITIALLY DEFERRED;
            """);
    }
}

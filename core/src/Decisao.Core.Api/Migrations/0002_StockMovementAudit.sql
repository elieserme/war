-- The transition table contains only the rows actually inserted by this statement.
-- Project the audited fields explicitly so future private columns stay out of the log.
CREATE FUNCTION public.core_audit_stock_movements() RETURNS trigger
    LANGUAGE plpgsql
    SET search_path TO 'pg_catalog', 'public'
    AS $$
DECLARE
    actor uuid := nullif(current_setting('core.actor_id', true), '')::uuid;
BEGIN
    INSERT INTO public.audit_logs
        (tenant_id, company_uuid, user_id, entity_name, entity_id, action, new_values, created_at)
    SELECT m.tenant_id, m.company_uuid, actor, 'StockMovement', m.id::text, 'create',
           to_jsonb(m), clock_timestamp()
    FROM (
        SELECT company_uuid, id, average_cost_after, balance_after, created_at, created_by,
               deleted_at, direction, notes, occurred_at, product_id, quantity, reason,
               reversal_of, source_id, source_type, total_cost, unit_cost, warehouse_id, tenant_id
        FROM inserted_movements
    ) m;
    RETURN NULL;
END $$;

DROP TRIGGER log_write ON public.stock_movement;

CREATE TRIGGER log_write AFTER UPDATE OR DELETE ON public.stock_movement
    FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('StockMovement');

CREATE TRIGGER log_insert AFTER INSERT ON public.stock_movement
    REFERENCING NEW TABLE AS inserted_movements
    FOR EACH STATEMENT EXECUTE FUNCTION public.core_audit_stock_movements();

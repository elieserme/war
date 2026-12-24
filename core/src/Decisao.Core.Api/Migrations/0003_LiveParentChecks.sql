create or replace function public.core_live_parent() returns trigger
language plpgsql set search_path to 'pg_catalog', 'public' as $$
declare alive boolean;
begin
    -- Reuse plans for frequent sale and stock checks without serializing each child row.
    if TG_TABLE_NAME in ('sales_order_item', 'stock_movement')
        and TG_ARGV[0] = 'product' and TG_ARGV[1] = 'product_id' then
        select true into alive from public.product
        where tenant_id = NEW.tenant_id and company_uuid = NEW.company_uuid
          and id = NEW.product_id and deleted_at is null for key share;
    elsif TG_TABLE_NAME = 'sales_order_item'
        and TG_ARGV[0] = 'sales_order' and TG_ARGV[1] = 'sales_order_id' then
        select true into alive from public.sales_order
        where tenant_id = NEW.tenant_id and company_uuid = NEW.company_uuid
          and id = NEW.sales_order_id and deleted_at is null for key share;
    elsif TG_TABLE_NAME = 'stock_movement'
        and TG_ARGV[0] = 'warehouse' and TG_ARGV[1] = 'warehouse_id' then
        select true into alive from public.warehouse
        where tenant_id = NEW.tenant_id and company_uuid = NEW.company_uuid
          and id = NEW.warehouse_id and deleted_at is null for key share;
    else
        execute format('SELECT true FROM public.%I
            WHERE tenant_id = $1 AND company_uuid = $2 AND id = $3 AND deleted_at IS NULL FOR KEY SHARE', TG_ARGV[0])
            into alive using NEW.tenant_id, NEW.company_uuid, (to_jsonb(NEW)->>TG_ARGV[1])::uuid;
    end if;
    if alive is not true then
        raise exception 'Inactive reference on %.%', TG_TABLE_NAME, TG_ARGV[1] using errcode = '23503';
    end if;
    return NEW;
end $$;

-- All changes, including the synthetic inactive parents, are rolled back.
begin;
do $$
declare
    company uuid := public.core_company('12345678000195');
    test record;
    inactive uuid;
    affected int;
begin
    for test in select * from (values
        ('sales_order_item','product','product_id'),
        ('sales_order_item','sales_order','sales_order_id'),
        ('stock_movement','product','product_id'),
        ('stock_movement','warehouse','warehouse_id')
    ) as refs(child,parent,field) loop
        inactive := uuidv7();
        execute format('insert into public.%1$I
            select (jsonb_populate_record(null::public.%1$I, to_jsonb(p) ||
                jsonb_build_object(''id'', $1, ''deleted_at'', now(), ''number'', 999999))).*
            from public.%1$I p where company_uuid = $2 and deleted_at is null limit 1', test.parent)
            using inactive, company;
        get diagnostics affected = row_count;
        if affected <> 1 then raise exception 'Missing fixture for %', test.parent; end if;
        begin
            execute format('update public.%1$I set %2$I = $1 where company_uuid = $2
                and id = (select id from public.%1$I where company_uuid = $2 limit 1)', test.child, test.field)
                using inactive, company;
            raise exception 'Inactive parent accepted on %.%', test.child, test.field;
        exception when foreign_key_violation then
            if sqlerrm <> format('Inactive reference on %s.%s', test.child, test.field) then raise; end if;
        end;
    end loop;
end $$;
rollback;

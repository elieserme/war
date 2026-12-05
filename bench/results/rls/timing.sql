select set_config('app.tenant_id', 'DEMO0731000108', false);
--;;
do $$
declare t0 timestamptz; n int; i int; r record;
begin
  t0 := clock_timestamp();
  for i in 1..3000 loop select count(*) into n from product where tenant_id = 'DEMO0731000108'; end loop;
  raise notice 'product count: % us', round(extract(epoch from clock_timestamp() - t0) * 1e6 / 3000, 1);
  t0 := clock_timestamp();
  for i in 1..3000 loop for r in select id, name from product where tenant_id = 'DEMO0731000108' order by name limit 20 loop end loop; end loop;
  raise notice 'product page: % us', round(extract(epoch from clock_timestamp() - t0) * 1e6 / 3000, 1);
  t0 := clock_timestamp();
  for i in 1..3000 loop select count(*) into n from financial_title where tenant_id = 'DEMO0731000108'; end loop;
  raise notice 'title count: % us', round(extract(epoch from clock_timestamp() - t0) * 1e6 / 3000, 1);
  t0 := clock_timestamp();
  for i in 1..3000 loop select count(*) into n from stock_movement where tenant_id = 'DEMO0731000108'; end loop;
  raise notice 'movement count: % us', round(extract(epoch from clock_timestamp() - t0) * 1e6 / 3000, 1);
end $$;

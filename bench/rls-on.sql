-- Row level security on every company table (bench/README-rls.md): the policy of the old Go
-- API (tenant_id = app.tenant_id), plus an empty app.tenant_id seeing every row, for the
-- global contexts of today's API (signin, the platform, the jobs), which read company tables
-- without a company. FORCE: the owner of the tables (the role of the API) is subject too.
-- The LEAKPROOF marks of the old db/privileged.sql keep the searches on their trigram indexes.
-- Run by a superuser on a database whose API connects as a role without BYPASSRLS.
DO $$
DECLARE
    t text;
    n int := 0;
BEGIN
    FOR t IN SELECT c.table_name FROM information_schema.columns c
             JOIN information_schema.tables x ON x.table_schema = c.table_schema AND x.table_name = c.table_name
             WHERE c.table_schema = 'public' AND c.column_name = 'tenant_id' AND x.table_type = 'BASE TABLE'
    LOOP
        EXECUTE format('drop policy if exists tenant_isolation on public.%I', t);
        EXECUTE format('alter table public.%I enable row level security', t);
        EXECUTE format('alter table public.%I force row level security', t);
        EXECUTE format($p$create policy tenant_isolation on public.%I
            using (tenant_id::text = current_setting('app.tenant_id', true)
                   or coalesce(current_setting('app.tenant_id', true), '') = '')
            with check (tenant_id::text = current_setting('app.tenant_id', true)
                   or coalesce(current_setting('app.tenant_id', true), '') = '')$p$, t);
        n := n + 1;
    END LOOP;
    RAISE NOTICE 'row level security on % tables', n;
END $$;
alter function public.search_text(text) leakproof;
alter function pg_catalog.textlike(text, text) leakproof;
select count(*) as tables_with_rls from pg_class c join pg_namespace s on s.oid = c.relnamespace
where s.nspname = 'public' and c.relrowsecurity and c.relforcerowsecurity;

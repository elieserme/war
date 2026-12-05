-- Undoes bench/rls-on.sql: no policy, no row level security, the functions not leakproof
-- (today's API, bench/README-rls.md).
DO $$
DECLARE
    t text;
BEGIN
    FOR t IN SELECT c.relname FROM pg_class c JOIN pg_namespace s ON s.oid = c.relnamespace
             WHERE s.nspname = 'public' AND c.relkind = 'r' AND (c.relrowsecurity OR c.relforcerowsecurity)
    LOOP
        EXECUTE format('drop policy if exists tenant_isolation on public.%I', t);
        EXECUTE format('alter table public.%I no force row level security', t);
        EXECUTE format('alter table public.%I disable row level security', t);
    END LOOP;
END $$;
alter function public.search_text(text) not leakproof;
alter function pg_catalog.textlike(text, text) not leakproof;

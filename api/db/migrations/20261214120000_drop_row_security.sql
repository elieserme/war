-- The row level security is gone (the API filters every statement by tenant_id, and never takes
-- another role): a database that had it (the old db/security.sql, applied at every start) loses
-- its policies, the RLS of its tables and the grants of decisao_tenant. Nothing to do on a new
-- database. The role itself needs a superuser, once and optional:
--   drop owned by decisao_tenant; drop role decisao_tenant;
DO $drop$
DECLARE
    t record;
BEGIN
    FOR t IN SELECT c.relname FROM pg_policy p JOIN pg_class c ON c.oid = p.polrelid
             JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE n.nspname = 'public' AND p.polname = 'tenant_isolation'
    LOOP
        EXECUTE format('DROP POLICY tenant_isolation ON public.%I', t.relname);
    END LOOP;
    FOR t IN SELECT c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p') AND c.relrowsecurity
    LOOP
        EXECUTE format('ALTER TABLE public.%I DISABLE ROW LEVEL SECURITY', t.relname);
    END LOOP;
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'decisao_tenant') THEN
        REVOKE ALL ON ALL TABLES IN SCHEMA public FROM decisao_tenant;
        REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM decisao_tenant;
        REVOKE ALL ON SCHEMA public FROM decisao_tenant;
    END IF;
END
$drop$;

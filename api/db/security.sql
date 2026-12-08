-- The row level security of the company tables (02 §6.1), applied by the API after the
-- migrations at every start (internal/tenancy/security.go), as the owner of the tables. Written
-- by hand, not a migration: it covers every table of public with a tenant_id, so a new company
-- table is under it from the start that migrates it. Idempotent, and it writes nothing when
-- everything is in place.
--
-- decisao_tenant is the role of the statements of a company (internal/core/session.go): it may
-- read and write every table, and on a company table the policy shows it only the rows whose
-- tenant_id is the app.tenant_id of its session (none when it is not set). The owner, the login
-- role of the API, is not subject to it (the tables are not forced): the migrations and the
-- global contexts (signin, the platform, the jobs) read every company. The explicit tenant_id
-- filter of each statement stays, and picks the rows by index; the policy checks them.
--
-- The role itself and the LEAKPROOF of the searches need a superuser: the API does both when it
-- connects as one (dev, tests), otherwise db/privileged.sql, once.
DO $security$
DECLARE
    t record;
BEGIN
    IF NOT has_schema_privilege('decisao_tenant', 'public', 'USAGE') THEN
        GRANT USAGE ON SCHEMA public TO decisao_tenant;
    END IF;
    FOR t IN SELECT c.oid, c.relname, c.relrowsecurity,
                    exists (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'tenant_id'
                            AND NOT a.attisdropped) AS company,
                    exists (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'tenant_isolation') AS policy
             FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p') AND pg_has_role(c.relowner, 'USAGE')
    LOOP
        -- Platform-internal and credential/token tables are never accessible to decisao_tenant.
        IF t.relname IN ('platform_account', 'platform_session', 'platform_audit', 'platform_fiscal_settings',
                         'acbr_token', 'company_deletion', 'payment_event', 'password_reset_token',
                         'contact_message', 'contact_reply') THEN
            IF has_table_privilege('decisao_tenant', t.oid, 'SELECT')
               OR has_table_privilege('decisao_tenant', t.oid, 'INSERT')
               OR has_table_privilege('decisao_tenant', t.oid, 'UPDATE')
               OR has_table_privilege('decisao_tenant', t.oid, 'DELETE') THEN
                EXECUTE format('REVOKE ALL ON public.%I FROM decisao_tenant', t.relname);
            END IF;
            CONTINUE;
        END IF;
        IF NOT has_table_privilege('decisao_tenant', t.oid, 'SELECT, INSERT, UPDATE, DELETE') THEN
            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON public.%I TO decisao_tenant', t.relname);
        END IF;
        IF t.company AND NOT t.policy THEN
            EXECUTE format($p$CREATE POLICY tenant_isolation ON public.%I TO decisao_tenant
                USING (tenant_id = current_setting('app.tenant_id', true))
                WITH CHECK (tenant_id = current_setting('app.tenant_id', true))$p$, t.relname);
        END IF;
        IF t.company AND NOT t.relrowsecurity THEN
            EXECUTE format('ALTER TABLE public.%I ENABLE ROW LEVEL SECURITY', t.relname);
        END IF;
    END LOOP;
    FOR t IN SELECT c.oid, c.relname FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE n.nspname = 'public' AND c.relkind = 'S' AND pg_has_role(c.relowner, 'USAGE')
               -- CASE: the planner may test the privilege before the relkind, and it fails on a
               -- relation that is not a sequence
               AND CASE WHEN c.relkind = 'S' THEN NOT has_sequence_privilege('decisao_tenant', c.oid, 'USAGE, SELECT, UPDATE') END
    LOOP
        EXECUTE format('GRANT USAGE, SELECT, UPDATE ON SEQUENCE public.%I TO decisao_tenant', t.relname);
    END LOOP;
END
$security$;

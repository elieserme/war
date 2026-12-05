-- What the owner of the database cannot do for the row level security (db/security.sql, 02
-- §6.1). Run by a superuser in the database of the API, whose owner is the user of the API:
-- docker/init-prod.sh on a new volume, by hand once on an existing database:
--
--   psql -d <the database> -f db/privileged.sql
--
-- The API runs it itself when it connects as a superuser (dev, tests; internal/tenancy/
-- security.go), and otherwise refuses to start without the role and warns without the
-- LEAKPROOF. Idempotent: run it again after restoring a dump (pg_dump does not carry the
-- LEAKPROOF of pg_catalog.textlike) and after a change of the body of public.search_text.

-- decisao_tenant, the role of the statements of a company: no login, taken by the API with SET
-- ROLE, so its user (the owner of the database) is a member
DO $privileged$
DECLARE
    owner text := (SELECT r.rolname FROM pg_database d JOIN pg_roles r ON r.oid = d.datdba
                   WHERE d.datname = current_database());
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'decisao_tenant') THEN
        CREATE ROLE decisao_tenant NOLOGIN;
    END IF;
    IF NOT pg_has_role(owner, 'decisao_tenant', 'MEMBER') THEN
        EXECUTE format('GRANT decisao_tenant TO %I', owner);
    END IF;
END
$privileged$;

-- The extensions and the function of the searches, as db/prelude.sql makes them (the same
-- body: the prelude leaves the function alone while it is the same), so a new database has
-- them before the API starts; the function belongs to the owner, who may change it later
CREATE EXTENSION IF NOT EXISTS pg_trgm WITH SCHEMA public;

CREATE EXTENSION IF NOT EXISTS unaccent WITH SCHEMA public;

DO $prelude$
BEGIN
    IF coalesce((SELECT prosrc FROM pg_proc WHERE oid = to_regprocedure('public.search_text(text)')), '')
       <> $body$ select lower(public.unaccent('public.unaccent'::regdictionary, value)) $body$ THEN
        CREATE OR REPLACE FUNCTION public.search_text(value text) RETURNS text
            LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
            AS $body$ select lower(public.unaccent('public.unaccent'::regdictionary, value)) $body$;
    END IF;
    EXECUTE format('ALTER FUNCTION public.search_text(text) OWNER TO %I',
        (SELECT r.rolname FROM pg_database d JOIN pg_roles r ON r.oid = d.datdba WHERE d.datname = current_database()));
END
$prelude$;

-- LEAKPROOF: under row level security a condition is used in an index only when its functions
-- are leakproof; otherwise PostgreSQL applies the policy first and the condition row by row.
-- The searches (?q=, core.PushSearch) are search_text(column) LIKE pattern, on the trigram
-- indexes of search_text: without this, every search reads all the rows of its company.
-- Neither raises an error from the values of a row (LIKE fails only on its pattern), so they
-- reveal nothing of the rows of another company.
ALTER FUNCTION public.search_text(text) LEAKPROOF;

ALTER FUNCTION pg_catalog.textlike(text, text) LEAKPROOF;

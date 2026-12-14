-- What the schema needs before its tables, and what Atlas diffs only for logged-in users: the
-- extensions and the functions. This file is written by hand and is not a migration: the API
-- applies it before the migrations at every start (internal/tenancy/migrate.go), so each
-- statement is idempotent (if not exists, or replace). db/schema.sql and the migrations use
-- these objects without creating them, and `mise run migration` diffs on a database that has
-- this file applied.
--
-- Changing a function: edit it here (create or replace keeps the indexes that use it; if its
-- result changes, a migration also reindexes them). Removing one: delete it here and drop it
-- in a migration, in the same commit.
CREATE EXTENSION IF NOT EXISTS pg_trgm WITH SCHEMA public;

CREATE EXTENSION IF NOT EXISTS unaccent WITH SCHEMA public;

-- The text of the search of the lists (02-api.md): without accents, then in lower case, as
-- lower() only changes ASCII letters under the C ctype of the database. Written only when it is
-- missing or its body changed: CREATE OR REPLACE takes away its LEAKPROOF, which only a
-- superuser gives (db/security.sql; without it the searches leave their indexes under the row
-- level security). A change of the body here: the API marks it again when it connects as a
-- superuser, otherwise run the end of db/security.sql as one.
DO $prelude$
BEGIN
    IF coalesce((SELECT prosrc FROM pg_proc WHERE oid = to_regprocedure('public.search_text(text)')), '')
       <> $body$ select lower(public.unaccent('public.unaccent'::regdictionary, value)) $body$ THEN
        CREATE OR REPLACE FUNCTION public.search_text(value text) RETURNS text
            LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
            AS $body$ select lower(public.unaccent('public.unaccent'::regdictionary, value)) $body$;
    END IF;
END
$prelude$;

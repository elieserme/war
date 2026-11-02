-- The text search of the lists (?q=): without accents and case, on trigram indexes.
-- search_text(v) is what is compared on both sides ("joão" = "JOAO"): the accents out first, so
-- lower() works under any ctype (under C it lowers ASCII only); it is immutable, so the
-- tenant schemas index it (0008_search.sql) with gin_trgm_ops, and like '%x%' uses the index.

create extension if not exists unaccent with schema public;
create extension if not exists pg_trgm with schema public;

create or replace function public.search_text(value text) returns text
    language sql immutable strict parallel safe
    as $$ select lower(public.unaccent('public.unaccent'::regdictionary, value)) $$;

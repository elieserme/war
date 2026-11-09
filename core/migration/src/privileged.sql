-- What the owner of the database cannot do, applied by a superuser right after the
-- migrations (DATABASE_ADMIN_URL, api::db::migrate). Idempotent, so it runs on every start
-- that migrates and puts back what a restore drops (a pg_dump does not carry the LEAKPROOF
-- of pg_catalog.textlike).
--
-- LEAKPROOF: under row level security, a condition is used in an index only when its
-- functions are leakproof; otherwise PostgreSQL applies the policy first and the condition
-- row by row. The searches (?q=, service::filters) are search_text(column) LIKE pattern, on
-- the trigram indexes of search_text: without this, every search reads the whole table.
-- Neither raises an error from the values of a row (LIKE fails only on its pattern), so
-- they reveal nothing of the rows of another company.
alter function public.search_text(text) leakproof;
alter function pg_catalog.textlike(text, text) leakproof;

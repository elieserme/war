-- The roles of the API (dev and the smoke test), neither a superuser nor BYPASSRLS:
--   decisao      owns the database and migrates it (Atlas, db/migrations);
--   decisao_app  the role the API connects as, granted the rows only, so the row level
--                security of the company tables always holds for it.
-- The same as docker/init-prod.sh and internal/testdb.
create role decisao login password 'decisao' nosuperuser;
create role decisao_app login password 'decisao' nosuperuser nobypassrls;
create database decisao owner decisao;
\connect decisao
-- What the migrations create from now on, for the API: the rows, never the DDL
alter default privileges for role decisao in schema public
    grant select, insert, update, delete on tables to decisao_app;
alter default privileges for role decisao in schema public
    grant usage, select on sequences to decisao_app;

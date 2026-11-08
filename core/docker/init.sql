-- Roles and database of the Rust API (dev). Neither role is a superuser nor BYPASSRLS.
create role decisao_core login password 'decisao';
create role decisao_core_app login password 'decisao';
create database decisao_core owner decisao_core;
\connect decisao_core
-- The extensions need a superuser; the migrations find them
create extension if not exists unaccent with schema public;
create extension if not exists pg_trgm with schema public;

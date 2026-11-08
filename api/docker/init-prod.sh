#!/bin/sh
# The roles of the database of the API, neither a superuser nor BYPASSRLS (02 §6.1): the owner
# (DB_USERNAME), which migrates it (the migrate service: Atlas, db/migrations), and the role
# of the API (DB_APP_USERNAME), granted the rows only, so the row level security of the
# company tables always holds for it. Runs once, on an empty volume.
set -eu
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" -v name="$DB_NAME" -v user="$DB_USERNAME" -v password="$DB_PASSWORD" \
    -v app="$DB_APP_USERNAME" -v app_password="$DB_APP_PASSWORD" <<'SQL'
create role :"user" login password :'password' nosuperuser nocreatedb nocreaterole;
create role :"app" login password :'app_password' nosuperuser nocreatedb nocreaterole nobypassrls;
create database :"name" owner :"user";
\connect :"name"
alter default privileges for role :"user" in schema public
    grant select, insert, update, delete on tables to :"app";
alter default privileges for role :"user" in schema public
    grant usage, select on sequences to :"app";
SQL

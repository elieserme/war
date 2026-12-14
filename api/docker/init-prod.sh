#!/bin/sh
# The owner of the database of the API: not a superuser (02 §6.1). Runs once, on an empty volume.
set -eu
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" -v name="$DB_NAME" -v user="$DB_USERNAME" -v password="$DB_PASSWORD" <<'SQL'
create role :"user" login password :'password' nosuperuser nocreatedb nocreaterole;
create database :"name" owner :"user";
SQL

#!/bin/sh
# The owner of the database of the API: not a superuser (02 §6.1). Runs once, on an empty volume.
set -eu
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" -v name="$DB_NAME" -v user="$DB_USERNAME" -v password="$DB_PASSWORD" <<'SQL'
create role :"user" login password :'password' nosuperuser nocreatedb nocreaterole;
create database :"name" owner :"user";
SQL
# What only a superuser does for the row level security (db/privileged.sql, 02 §6.1): the role
# of the companies and the LEAKPROOF of the searches, in the database of the API. A volume made
# before it: docker compose -f docker-compose.prod.yml exec database sh -c
# 'psql -U "$POSTGRES_USER" -d "$DB_NAME" -f /privileged.sql'
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$DB_NAME" -f /privileged.sql

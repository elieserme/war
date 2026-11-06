#!/bin/sh
# Writes the user of the API for PgBouncer from the environment, so the password is never in a
# file of the repository, and starts it with docker/pgbouncer.ini.
set -eu
: "${DB_USERNAME:?set DB_USERNAME}"
: "${DB_PASSWORD:?set DB_PASSWORD}"
umask 077
# The format of auth_file: "user" "password", with a double quote written twice
quote() { printf '"%s"' "$(printf '%s' "$1" | sed 's/"/""/g')"; }
printf '%s %s\n' "$(quote "$DB_USERNAME")" "$(quote "$DB_PASSWORD")" > /run/pgbouncer/userlist.txt
exec pgbouncer /etc/pgbouncer/pgbouncer.ini

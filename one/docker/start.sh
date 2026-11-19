#!/bin/sh
# The entrypoint of the image: the migrations first when MIGRATE_AT_START (the api service; the
# worker and beat leave it off), then the command (gunicorn, celery worker or celery beat).
set -e
case "$(echo "${MIGRATE_AT_START:-true}" | tr '[:upper:]' '[:lower:]')" in
  true|1|yes) python manage.py migrate --noinput ;;
esac
exec "$@"

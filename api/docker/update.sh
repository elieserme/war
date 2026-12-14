#!/bin/sh
# The self-update of the server: the API takes the image the CI publishes from main
# (API_IMAGE, .github/workflows/api.yml) by itself. Run by cron every 5 minutes
# (docker/decisao-update.cron, docs/01 §6); by hand, ./docker/update.sh in the folder of
# docker-compose.prod.yml.
#
# It pulls API_IMAGE and, only when the image changed, recreates the api container and waits for
# its health check (the database is not touched). One process: while it restarts (a few seconds,
# plus the migrations of the new image) Cloudflare answers 502 and the clients retry. A new image
# that does not get healthy is logged to syslog with the tag decisao-update. Roll back by hand
# with API_IMAGE=<docker-user>/api:<sha of a good commit> in .env (the CI also tags each image by
# its commit), then this script again.
set -eu

cd "$(dirname "$0")/.."

# cron starts a run every 5 minutes whether the last one ended or not: a slow pull plus the
# 2 minutes of the health check must not run two updates at once. The second one just leaves.
exec 9>"${TMPDIR:-/tmp}/decisao-update.lock"
flock -n 9 || exit 0

# Quiet: a run with nothing new writes nothing to the log
compose() { docker compose --progress quiet -f docker-compose.prod.yml "$@"; }

compose pull --quiet api
before=$(compose ps -q api 2>/dev/null || true)
# A new image migrates the database when it starts: a backup first (docker/backup.sh, label
# pre-update). A backup that fails cancels the update, with the API as it was; SKIP_BACKUP=1
# updates without one. Not on the first start (no api container yet: the database is empty).
if [ -n "$before" ] && [ "${SKIP_BACKUP:-0}" != 1 ]; then
  running=$(docker inspect --format '{{.Image}}' "$before")
  pulled=$(docker image inspect --format '{{.Id}}' "$(compose config --images api)")
  if [ "$running" != "$pulled" ]; then
    /bin/sh docker/backup.sh pre-update || {
      echo "decisao-update: the backup before the update failed: the api was not updated (SKIP_BACKUP=1 to update without one)" >&2
      exit 1
    }
  fi
fi
# up -d recreates the container only when its image (or its settings) changed
compose up -d --no-build --no-deps --wait --wait-timeout 120 api || {
  echo "decisao-update: api did not get healthy; see docker compose logs api" >&2
  exit 1
}
if [ "$before" != "$(compose ps -q api)" ]; then
  echo "decisao-update: updated api to $(compose images -q api | head -n 1)"
  # The image replaced, untagged by the pull, once the new one is healthy (never one in use)
  docker image prune --force >/dev/null
fi

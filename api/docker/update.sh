#!/bin/sh
# The self-update of the server: the API takes the image the CI publishes from main
# (API_IMAGE, .github/workflows/api.yml) by itself. Run by cron every 5 minutes
# (docker/decisao-update.cron, docs/01 §6); by hand, ./docker/update.sh in the folder of
# docker-compose.prod.yml.
#
# It pulls API_IMAGE and, only when the image changed, recreates the replicas (api, api-2)
# one at a time, each waiting for its health check, while Caddy sends the requests to the
# other one: no downtime (the database is not touched). The first new replica applies the
# migrations as it starts, while the old one still serves: a migration must suit the old code
# too (only add: a table, an optional column). A new image that does not get healthy stops
# the run on the first replica (logged to syslog with the tag decisao-update): the other keeps
# serving the old image. Roll back by hand with API_IMAGE=<docker-user>/api:<sha of a good
# commit> in .env (the CI also tags each image by its commit), then this script again.
set -eu

cd "$(dirname "$0")/.."

# cron starts a run every 5 minutes whether the last one ended or not: a slow pull plus the
# 2 minutes of each health check must not run two updates at once. The second one just leaves.
exec 9>"${TMPDIR:-/tmp}/decisao-update.lock"
flock -n 9 || exit 0

# Quiet: a run with nothing new writes nothing to the log
compose() { docker compose --progress quiet -f docker-compose.prod.yml "$@"; }

# The replicas of the API, as the compose file names them
replicas=$(compose config --services | grep -E '^api(-[0-9]+)?$' | sort)

compose pull --quiet api
updated=""
for replica in $replicas; do
  before=$(compose ps -q "$replica" 2>/dev/null || true)
  # up -d recreates the container only when its image (or its settings) changed
  compose up -d --no-build --no-deps --wait --wait-timeout 120 "$replica" || {
    echo "decisao-update: $replica did not get healthy; see docker compose logs $replica" >&2
    exit 1
  }
  if [ "$before" != "$(compose ps -q "$replica")" ]; then
    updated="$updated $replica"
    # Caddy checks /health/ready every 2 s: the new one is back in the rotation before the
    # next replica goes down
    sleep 6
  fi
done

if [ -n "$updated" ]; then
  echo "decisao-update: updated$updated to $(compose images -q api | head -n 1)"
  # The images replaced, untagged by the pull, once the new ones are healthy (never one in use)
  docker image prune --force >/dev/null
fi

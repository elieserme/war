#!/bin/sh
# The self-update of the server: the API takes the image the CI publishes from main
# (API_IMAGE, .github/workflows/backend.yml) by itself. Run by decisao-update.timer every 5 minutes
# (docs/01 §6); by hand, ./docker/update.sh in the folder of docker-compose.prod.yml.
#
# It pulls API_IMAGE and, only when the image changed, recreates the api container (the
# database is not touched) and waits for its health check. The new API applies its
# migrations as it starts. A new image that does not get healthy fails the run (journalctl
# -u decisao-update) and is left as it is: roll back by hand with API_IMAGE=<docker-user>/
# api-dotnet:<sha of a good commit> in .env (the CI also tags each image by its commit), then this
# script again. A rollback past a migration needs the old code to accept the new schema.
set -eu

cd "$(dirname "$0")/.."
# Quiet: a run with nothing new writes nothing to the journal
compose() { docker compose --progress quiet -f docker-compose.prod.yml "$@"; }

# The image of the running container, before and after the pull
running() { compose images -q api 2>/dev/null | head -n 1; }

before=$(running)
compose pull --quiet api
# up -d recreates the container only when its image (or its settings) changed
compose up -d --no-build --wait --wait-timeout 120 api || {
  echo "decisao-update: the api did not get healthy; see docker compose logs api" >&2
  exit 1
}
after=$(running)

if [ "$before" != "$after" ]; then
  echo "decisao-update: api updated (${before:-none} -> $after)"
  # The images replaced, untagged by the pull, once the new one is healthy (never one in use)
  docker image prune --force >/dev/null
fi

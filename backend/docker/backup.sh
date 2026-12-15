#!/bin/sh
# A backup of the database of docker-compose.prod.yml: pg_dump (custom format) and the roles,
# taken inside the container database, kept in BACKUP_DIR and, with the S3 of .env.backup, sent
# there too (rclone on the server). Then the old ones are deleted: the local ones after
# KEEP_LOCAL_DAYS, the ones in the bucket after RETENTION_DAYS.
#
#   ./docker/backup.sh [label]      # the label goes in the name of the files
#
# By cron once a day (docker/decisao-backup.cron), by docker/update.sh before a new image
# migrates the database (label pre-update: a backup that fails cancels the update) or by hand.
# The settings: cp .env.backup.example .env.backup (docs/01 §6); without the file, only local.
#
# To restore one (the API stopped, on an empty database):
#   docker compose -f docker-compose.prod.yml stop api
#   docker compose -f docker-compose.prod.yml exec -T database \
#     sh -c 'pg_restore -U postgres --clean --if-exists --no-owner --role="$DB_USERNAME" -d "$DB_NAME"' <backups/<file>.dump
#   docker compose -f docker-compose.prod.yml start api
set -eu

cd "$(dirname "$0")/.."

BACKUP_DIR=backups
KEEP_LOCAL_DAYS=7
RETENTION_DAYS=30
S3_ENDPOINT=
S3_REGION=auto
S3_BUCKET=
S3_PREFIX=postgres
S3_ACCESS_KEY_ID=
S3_SECRET_ACCESS_KEY=
if [ -f .env.backup ]; then
  # shellcheck disable=SC1091
  . ./.env.backup
fi

label=${1:-}
compose() { docker compose --progress quiet -f docker-compose.prod.yml "$@"; }
# In the database container: its own tools, by the local socket (no password)
database() { compose exec -T database "$@"; }

mkdir -p "$BACKUP_DIR"
chmod 0700 "$BACKUP_DIR"

exec 8>"$BACKUP_DIR/.lock"
# The cron leaves when one is running; a labeled one (pre-update) waits for it, to make its own
if [ -n "$label" ]; then
  flock 8
else
  flock -n 8 || { echo "decisao-net-backup: another backup is running"; exit 0; }
fi

stamp=$(date -u +%Y%m%dT%H%M%SZ)${label:+-$label}
dump="$BACKUP_DIR/decisao-$stamp.dump"
globals="$BACKUP_DIR/globals-$stamp.sql"
# A backup that stops halfway leaves no file that looks like one
trap 'rm -f "$dump.part" "$globals.part"' EXIT

# shellcheck disable=SC2016
database sh -c 'pg_dump -U "${POSTGRES_USER:-postgres}" --format=custom --compress=zstd:6 --dbname="$DB_NAME"' >"$dump.part"
# shellcheck disable=SC2016
database sh -c 'pg_dumpall -U "${POSTGRES_USER:-postgres}" --globals-only --no-role-passwords' >"$globals.part"
# A dump that pg_restore cannot read is not a backup
database pg_restore --list <"$dump.part" >/dev/null
mv "$dump.part" "$dump"
mv "$globals.part" "$globals"
chmod 0600 "$dump" "$globals"
echo "decisao-net-backup: made $dump ($(du -h "$dump" | cut -f1))"

if [ -n "$S3_BUCKET" ]; then
  command -v rclone >/dev/null || { echo "decisao-net-backup: rclone is not installed: the backup stayed in $BACKUP_DIR only" >&2; exit 1; }
  # rclone without a config file: the remote "backup" from the environment
  export RCLONE_CONFIG_BACKUP_TYPE=s3 RCLONE_CONFIG_BACKUP_PROVIDER=Other
  export RCLONE_CONFIG_BACKUP_ENDPOINT="$S3_ENDPOINT" RCLONE_CONFIG_BACKUP_REGION="$S3_REGION"
  export RCLONE_CONFIG_BACKUP_ACCESS_KEY_ID="$S3_ACCESS_KEY_ID" RCLONE_CONFIG_BACKUP_SECRET_ACCESS_KEY="$S3_SECRET_ACCESS_KEY"
  # A key that only writes to the bucket cannot check or create it
  export RCLONE_CONFIG_BACKUP_NO_CHECK_BUCKET=true
  target="backup:$S3_BUCKET/$S3_PREFIX"
  rclone copyto --s3-no-check-bucket "$dump" "$target/$(basename "$dump")"
  rclone copyto --s3-no-check-bucket "$globals" "$target/$(basename "$globals")"
  echo "decisao-net-backup: sent $(basename "$dump") to $target"
  if [ "$RETENTION_DAYS" -gt 0 ]; then
    rclone delete --min-age "${RETENTION_DAYS}d" "$target" ||
      echo "decisao-net-backup: the old backups were not deleted from the bucket (a key without delete?)" >&2
  fi
fi

if [ "$KEEP_LOCAL_DAYS" -gt 0 ]; then
  find "$BACKUP_DIR" -maxdepth 1 -type f \( -name 'decisao-*.dump' -o -name 'globals-*.sql' \) \
    -mtime +"$KEEP_LOCAL_DAYS" -exec rm -f {} +
fi

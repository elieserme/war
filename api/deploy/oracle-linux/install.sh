#!/bin/bash
# Production without Docker, on Oracle Linux 9: PostgreSQL (PGDG), the API under supervisor (EPEL)
# and a daily backup of the database to an S3-compatible storage (rclone). The same as
# deploy/debian/install.sh, with the packages, paths and services of Oracle Linux; it also opens
# the port of the API in firewalld to the IP ranges of Cloudflare only (refreshed weekly) and
# leaves SELinux enforcing. Run as root, from any
# folder, with the binary of the API built for the server:
#
#   CGO_ENABLED=0 GOOS=linux GOARCH=arm64 go build -trimpath -ldflags="-s -w" -o decisao ./cmd/decisao
#   scp decisao install.sh server: && ssh server sudo ./install.sh ./decisao
#
# Idempotent: the first run installs everything; a later one with a new binary backs the
# database up (to the S3 of backup.env, or locally to /var/backups/decisao when it is not set;
# SKIP_BACKUP=1 skips it), replaces the binary and restarts the API (the migrations run as it
# starts), and keeps the configuration, the keys and the data. A failed backup stops the update.
# What the script makes and never overwrites:
#
#   /etc/decisao/api.env      the settings of the API (02 §4): fill in the CHANGE_ME, then run again
#   /etc/decisao/backup.env   the S3 of the backups: fill in the CHANGE_ME
#   /etc/decisao/jwt/         the RSA pair of the tokens (made on the first run)
#   /etc/decisao/tls/         the Cloudflare Origin CA certificate, its key and the origin-pull CA
#
# The API connects to PostgreSQL by its Unix socket with peer authentication: the system user
# APP_USER is also the role that owns the database, so there is no database password. Logs:
# /var/log/decisao/api.log (supervisor rotates it), the backups in the journal (tag decisao-backup).
#
#   supervisorctl status|restart|tail -f decisao-api
#   /usr/local/lib/decisao/backup-postgres                  # a backup now
#   sudo -u decisao /usr/local/lib/decisao/run-api seed-demo   # a demonstration company (optional)
#   sudo -u decisao PLATFORM_OPERATOR_PASSWORD='...' /usr/local/lib/decisao/run-api \
#     platform-operator --email you@example.com --name "Your Name"   # the first operator (docs/05)
#
# Restoring a backup (it holds the database of the API; the API stopped meanwhile):
#
#   set -a; . /etc/decisao/backup.env; set +a
#   rclone lsl "backup:$S3_BUCKET/$S3_PREFIX/"                         # the backups there
#   rclone copyto "backup:$S3_BUCKET/$S3_PREFIX/<file>.dump" /tmp/restore.dump
#   supervisorctl stop decisao-api
#   runuser -u postgres -- /usr/pgsql-18/bin/dropdb --if-exists decisao
#   runuser -u postgres -- /usr/pgsql-18/bin/createdb --owner decisao decisao
#   runuser -u decisao -- /usr/pgsql-18/bin/pg_restore --no-owner --dbname decisao /tmp/restore.dump
#   supervisorctl start decisao-api
set -euo pipefail

PG_VERSION=${PG_VERSION:-18}
DB_NAME=${DB_NAME:-decisao}
APP_USER=${APP_USER:-decisao}
# The port of the API on the server: 443 for Cloudflare in "Full (strict)"
API_PORT=${API_PORT:-443}
# The daily backup, in the local time of the server (minute hour)
BACKUP_AT=${BACKUP_AT:-"17 3"}
# firewalld: the port of the API only from the IP ranges of Cloudflare (0: from anywhere)
CLOUDFLARE_ONLY=${CLOUDFLARE_ONLY:-1}

ETC=/etc/decisao
LIB=/usr/local/lib/decisao
LOG=/var/log/decisao
BIN=/usr/local/bin/decisao
PGBIN=/usr/pgsql-$PG_VERSION/bin
PGSERVICE=postgresql-$PG_VERSION

say() { printf '\n==> %s\n' "$*"; }
die() { printf 'install.sh: %s\n' "$*" >&2; exit 1; }

[ "$(id -u)" -eq 0 ] || die "run as root (sudo $0 ...)"
BINARY=${1:-}
[ -n "$BINARY" ] || die "usage: $0 <the binary of the API, built with GOOS=linux CGO_ENABLED=0>"
[ -f "$BINARY" ] || die "$BINARY: no such file"
[ "$(head -c 4 "$BINARY" | od -An -c | tr -d ' ')" = '177ELF' ] || die "$BINARY: not a Linux executable"
# shellcheck disable=SC1091
. /etc/os-release
[ "${ID:-}" = ol ] && [ "${VERSION_ID%%.*}" = 9 ] || echo "install.sh: made for Oracle Linux 9, this is ${PRETTY_NAME:-unknown}" >&2
case "$(uname -m)" in
  x86_64) ARCH=amd64 ;;
  aarch64) ARCH=arm64 ;;
  *) die "unsupported architecture $(uname -m)" ;;
esac

say "Packages"
# supervisor (and rclone, when it is there) come from EPEL
dnf install -y -q oracle-epel-release-el9 dnf-plugins-core >/dev/null
dnf config-manager --enable ol9_developer_EPEL >/dev/null
dnf install -y -q ca-certificates curl supervisor cronie libcap openssl glibc-langpack-en >/dev/null
if ! command -v rclone >/dev/null; then
  dnf install -y -q rclone >/dev/null 2>&1 ||
    dnf install -y -q "https://downloads.rclone.org/rclone-current-linux-$ARCH.rpm" >/dev/null
fi

say "PostgreSQL $PG_VERSION (download.postgresql.org)"
if ! rpm -q pgdg-redhat-repo >/dev/null 2>&1; then
  dnf install -y -q "https://download.postgresql.org/pub/repos/yum/reporpms/EL-9-$(uname -m)/pgdg-redhat-repo-latest.noarch.rpm" >/dev/null
fi
# The PostgreSQL of AppStream would shadow the one of PGDG
dnf -qy module disable postgresql >/dev/null 2>&1 || true
# contrib: pg_trgm and unaccent (db/prelude.sql)
dnf install -y -q "postgresql$PG_VERSION-server" "postgresql$PG_VERSION-contrib" >/dev/null
if [ ! -f "/var/lib/pgsql/$PG_VERSION/data/PG_VERSION" ]; then
  # Peer for the Unix socket (the API, the backups); UTF-8 in en_US, as the Docker image
  PGSETUP_INITDB_OPTIONS="--auth-local=peer --auth-host=scram-sha-256 --encoding=UTF8 --locale=en_US.UTF-8" \
    "$PGBIN/postgresql-$PG_VERSION-setup" initdb >/dev/null
fi
systemctl enable --now "$PGSERVICE" >/dev/null
psql_admin() { (cd / && runuser -u postgres -- "$PGBIN/psql" -v ON_ERROR_STOP=1 -qtAX "$@"); }

# Tuned once, on the first run (a later ALTER SYSTEM by hand stays): the time zone of the API,
# and the memory for a server that runs the API next to the database
if ! psql_admin -c "select 1 from pg_file_settings where sourcefile like '%postgresql.auto.conf' and name = 'shared_buffers'" | grep -q 1; then
  ram_mb=$(awk '/MemTotal/ {print int($2 / 1024)}' /proc/meminfo)
  psql_admin -c "alter system set timezone = 'America/Sao_Paulo'" \
    -c "alter system set log_timezone = 'America/Sao_Paulo'" \
    -c "alter system set shared_buffers = '$((ram_mb / 4))MB'" \
    -c "alter system set effective_cache_size = '$((ram_mb / 2))MB'" \
    -c "alter system set max_connections = 100"
  systemctl restart "$PGSERVICE"
fi

say "User $APP_USER, role and database $DB_NAME"
id "$APP_USER" >/dev/null 2>&1 ||
  useradd --system --home-dir "/var/lib/$APP_USER" --create-home --shell /sbin/nologin "$APP_USER"
# Not a superuser: it owns its database, creates the extensions (trusted) and runs the migrations
psql_admin -v user="$APP_USER" <<'SQL'
select format('create role %I login nosuperuser nocreatedb nocreaterole', :'user')
where not exists (select 1 from pg_roles where rolname = :'user') \gexec
SQL
psql_admin -v user="$APP_USER" -v db="$DB_NAME" <<'SQL'
select format('create database %I owner %I', :'db', :'user')
where not exists (select 1 from pg_database where datname = :'db') \gexec
SQL

say "Configuration in $ETC"
install -d -m 0750 -o root -g "$APP_USER" "$ETC" "$ETC/jwt" "$ETC/tls"
install -d -m 0755 "$LIB"
install -d -m 0750 -o "$APP_USER" -g "$APP_USER" "$LOG"
if [ ! -f "$ETC/jwt/private.pem" ]; then
  openssl genrsa -out "$ETC/jwt/private.pem" 2048 2>/dev/null
  openssl rsa -in "$ETC/jwt/private.pem" -pubout -out "$ETC/jwt/public.pem" 2>/dev/null
fi
chown root:"$APP_USER" "$ETC"/jwt/*.pem
chmod 0640 "$ETC"/jwt/*.pem

if [ ! -f "$ETC/api.env" ]; then
  # Read by run-api with `set -a; . api.env`: shell syntax, values in single quotes
  cat >"$ETC/api.env" <<EOF
# The settings of the API (docs/02 §4), sourced by $LIB/run-api: KEY='value', one per line.
# After a change: supervisorctl restart decisao-api

DATABASE_URL='Host=/run/postgresql;Database=$DB_NAME;Username=$APP_USER'
DATABASE_MAX_CONNECTIONS='40'
PORT='$API_PORT'
TZ='America/Sao_Paulo'
LOG_LEVEL='info'
# The memory of the Go runtime (no container limit here): about 80% of what the API may use
GOMEMLIMIT='800MiB'

JWT_PRIVATE_KEY_LOCATION='$ETC/jwt/private.pem'
JWT_PUBLIC_KEY_LOCATION='$ETC/jwt/public.pem'
# The Cloudflare Origin CA certificate and its key, and the origin-pull CA of the Authenticated
# Origin Pulls (turn it on in Cloudflare first): only Cloudflare connects (docs/01 §6)
TLS_CERT_FILE='$ETC/tls/origin.pem'
TLS_KEY_FILE='$ETC/tls/origin-key.pem'
TLS_CLIENT_CA_FILE='$ETC/tls/origin-pull-ca.pem'

WEB_URL='https://app.decisao.net'
ADMIN_URL='https://admin.decisao.net'
WEBSITE_URL='https://decisao.net'
CORS_ENABLED='true'

STORAGE_BACKEND='s3'
S3_ENDPOINT='CHANGE_ME'
S3_REGION='us-east-1'
S3_BUCKET='CHANGE_ME'
S3_ACCESS_KEY_ID='CHANGE_ME'
S3_SECRET_ACCESS_KEY='CHANGE_ME'
S3_PUBLIC_BASE_URL=''
S3_FORCE_PATH_STYLE='false'

MAIL_MOCK='false'
MAIL_FROM='decisao.net <nao-responda@decisao.net>'
SUPPORT_EMAIL='suporte@decisao.net'
SMTP_HOST='CHANGE_ME'
SMTP_PORT='587'
SMTP_USERNAME=''
SMTP_PASSWORD=''
SMTP_TLS='true'

TENANT_INACTIVE_DAYS='90'
TENANT_RETENTION_ENABLED='true'
PLATFORM_TOTP_KEY=''
EXPO_PUSH_ACCESS_TOKEN=''

BILLING_TRIAL_DAYS='14'
BILLING_INVOICE_DAYS_BEFORE='5'
BILLING_GRACE_DAYS='7'
MERCADOPAGO_ACCESS_TOKEN=''
MERCADOPAGO_PUBLIC_KEY=''
MERCADOPAGO_WEBHOOK_SECRET=''
MERCADOPAGO_NOTIFICATION_URL='https://api.decisao.net/v1/billing/mercadopago/webhook'

ACBR_CLIENT_ID=''
ACBR_CLIENT_SECRET=''
ACBR_BASE_URL='https://prod.acbr.api.br'
FISCAL_TECH_CNPJ=''
FISCAL_TECH_CONTACT=''
FISCAL_TECH_EMAIL=''
FISCAL_TECH_PHONE=''
EOF
fi
chown root:"$APP_USER" "$ETC/api.env"
chmod 0640 "$ETC/api.env"

if [ ! -f "$ETC/backup.env" ]; then
  cat >"$ETC/backup.env" <<'EOF'
# The backups of PostgreSQL (/usr/local/lib/decisao/backup-postgres), to an S3-compatible
# storage by rclone: a bucket apart from the files of the API, with a key that only writes there.
S3_ENDPOINT='CHANGE_ME'
S3_REGION='auto'
S3_BUCKET='CHANGE_ME'
S3_PREFIX='postgres'
S3_ACCESS_KEY_ID='CHANGE_ME'
S3_SECRET_ACCESS_KEY='CHANGE_ME'
# Backups older than this are deleted from the bucket after each new one (0: never)
RETENTION_DAYS='30'
EOF
fi
chown root:root "$ETC/backup.env"
chmod 0600 "$ETC/backup.env"

say "Backups of PostgreSQL"
cat >"$LIB/backup-postgres" <<EOF
#!/bin/bash
# A backup of the database $DB_NAME (pg_dump, custom format) and of the roles, to the S3 of
# $ETC/backup.env; then the ones older than RETENTION_DAYS are deleted there. By cron
# (/etc/cron.d/decisao-backup), by install.sh before it replaces the API (label pre-update) or
# by hand; the result goes to the journal (tag decisao-backup).
#   backup-postgres [label]     # the label goes in the name of the files
set -euo pipefail
log() { logger -t decisao-backup -- "\$*"; echo "\$*"; }
set -a
. $ETC/backup.env
set +a
if grep -q CHANGE_ME $ETC/backup.env; then
  log "not configured: fill in $ETC/backup.env"
  exit 1
fi
# rclone without a config file: the remote "backup" from the environment
export RCLONE_CONFIG_BACKUP_TYPE=s3 RCLONE_CONFIG_BACKUP_PROVIDER=Other
export RCLONE_CONFIG_BACKUP_ENDPOINT="\$S3_ENDPOINT" RCLONE_CONFIG_BACKUP_REGION="\$S3_REGION"
export RCLONE_CONFIG_BACKUP_ACCESS_KEY_ID="\$S3_ACCESS_KEY_ID" RCLONE_CONFIG_BACKUP_SECRET_ACCESS_KEY="\$S3_SECRET_ACCESS_KEY"
# A key that only writes to the bucket cannot check or create it
export RCLONE_CONFIG_BACKUP_NO_CHECK_BUCKET=true

exec 9>/run/decisao-backup.lock
# The cron leaves when one is running; a labeled one (pre-update) waits for it, to make its own
if [ -n "\${1:-}" ]; then
  flock 9
else
  flock -n 9 || { log "another backup is running"; exit 0; }
fi

stamp=\$(date -u +%Y%m%dT%H%M%SZ)\${1:+-\$1}
work=\$(mktemp -d /var/tmp/decisao-backup.XXXXXX)
trap 'rm -rf "\$work"' EXIT
chmod 0700 "\$work"
dump="\$work/$DB_NAME-\$stamp.dump"
globals="\$work/globals-\$stamp.sql"
cd /
runuser -u postgres -- $PGBIN/pg_dump --format=custom --dbname=$DB_NAME >"\$dump"
runuser -u postgres -- $PGBIN/pg_dumpall --globals-only --no-role-passwords >"\$globals"
# A dump that pg_restore cannot read is not sent
$PGBIN/pg_restore --list "\$dump" >/dev/null
target="backup:\$S3_BUCKET/\$S3_PREFIX"
rclone copyto --s3-no-check-bucket "\$dump" "\$target/\$(basename "\$dump")"
rclone copyto --s3-no-check-bucket "\$globals" "\$target/\$(basename "\$globals")"
log "sent \$(basename "\$dump") (\$(du -h "\$dump" | cut -f1)) to \$target"
if [ "\${RETENTION_DAYS:-0}" -gt 0 ]; then
  rclone delete --min-age "\${RETENTION_DAYS}d" "\$target" ||
    log "the old backups were not deleted (a key without delete?)"
fi
EOF
chmod 0700 "$LIB/backup-postgres"

cat >/etc/cron.d/decisao-backup <<EOF
# The daily backup of PostgreSQL to S3 ($LIB/backup-postgres); what each run did:
# journalctl -t decisao-backup
SHELL=/bin/sh
PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin
$BACKUP_AT * * * root $LIB/backup-postgres >/dev/null 2>&1
EOF
chmod 0644 /etc/cron.d/decisao-backup
systemctl enable --now crond >/dev/null

say "The API"
if [ ! -f "$BIN" ] || ! cmp -s "$BINARY" "$BIN"; then
  # A backup before the new binary migrates the database (not on the first install: the
  # database is still empty). Without the S3 of backup.env, a local dump. A failed backup stops
  # here, with the API as it was; SKIP_BACKUP=1 updates without one.
  if [ -f "$BIN" ] && [ "${SKIP_BACKUP:-0}" != 1 ]; then
    if grep -q CHANGE_ME "$ETC/backup.env"; then
      install -d -m 0700 /var/backups/decisao
      local_dump=/var/backups/decisao/$DB_NAME-$(date -u +%Y%m%dT%H%M%SZ)-pre-update.dump
      echo "No S3 in $ETC/backup.env: a local backup in $local_dump (delete the old ones by hand)"
      (cd / && runuser -u postgres -- "$PGBIN/pg_dump" --format=custom \
        --dbname="$DB_NAME") >"$local_dump" || { rm -f "$local_dump"; die "the backup before the update failed: the API was not replaced"; }
      "$PGBIN/pg_restore" --list "$local_dump" >/dev/null || die "the backup $local_dump is not readable: the API was not replaced"
    else
      "$LIB/backup-postgres" pre-update || die "the backup before the update failed: the API was not replaced (SKIP_BACKUP=1 to update without one)"
    fi
  fi
  install -m 0755 "$BINARY" "$BIN.new"
  # Port 443 without root
  setcap cap_net_bind_service=+ep "$BIN.new"
  mv -f "$BIN.new" "$BIN"
  updated=1
else
  updated=0
fi

cat >"$LIB/run-api" <<EOF
#!/bin/sh
# The API with its settings ($ETC/api.env), as supervisor runs it (and the one-off commands:
# seed-demo, platform-operator). Run as $APP_USER.
set -a
. $ETC/api.env
set +a
# The event streams of the sync hold a connection each
ulimit -n 65536 2>/dev/null || true
exec $BIN "\$@"
EOF
chmod 0755 "$LIB/run-api"

cat >/etc/supervisord.d/decisao-api.ini <<EOF
[program:decisao-api]
command=$LIB/run-api
user=$APP_USER
directory=/var/lib/$APP_USER
autostart=true
autorestart=true
startsecs=5
startretries=10
; SIGTERM: the requests in flight finish (up to 30 s)
stopsignal=TERM
stopwaitsecs=35
stopasgroup=true
killasgroup=true
redirect_stderr=true
stdout_logfile=$LOG/api.log
stdout_logfile_maxbytes=20MB
stdout_logfile_backups=5
EOF

say "Starting"
systemctl enable --now supervisord >/dev/null

# firewalld is on by default. The port of the API only from Cloudflare: a zone "cloudflare"
# whose sources are the ipsets of its ranges (https://www.cloudflare.com/ips/), with the port
# open; the default zone (SSH and the rest) does not have it. The ranges change rarely: they
# are read again every week (cloudflare-ips, /etc/cron.d/decisao-cloudflare-ips).
cat >"$LIB/cloudflare-ips" <<'SCRIPT'
#!/bin/bash
# The IP ranges of Cloudflare into the ipsets cloudflare4 and cloudflare6 of firewalld, from
# https://www.cloudflare.com/ips-v4 and ips-v6. A download that fails or looks wrong changes
# nothing. By install.sh and weekly by cron; the result goes to the journal (tag decisao-firewall).
set -euo pipefail
log() { logger -t decisao-firewall -- "$*"; echo "$*"; }
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
changed=0
for family in 4 6; do
  curl -fsS --max-time 30 "https://www.cloudflare.com/ips-v$family" -o "$work/new" ||
    { log "ips-v$family: download failed, the ranges stay as they were"; exit 1; }
  # One CIDR per line, and at least a few: else it is not the list
  if [ "$family" = 4 ]; then
    pattern='^[0-9]{1,3}(\.[0-9]{1,3}){3}/[0-9]{1,2}$'
  else
    pattern='^[0-9a-f:]+/[0-9]{1,3}$'
  fi
  tr -d '\r' <"$work/new" | grep -Ev '^[[:space:]]*$' | sort -u >"$work/want"
  if [ "$(wc -l <"$work/want")" -lt 3 ] || grep -Evq "$pattern" "$work/want"; then
    log "ips-v$family: unexpected content, the ranges stay as they were"
    exit 1
  fi
  firewall-cmd --permanent --ipset="cloudflare$family" --get-entries | tr ' ' '\n' | grep -v '^$' | sort -u >"$work/have" || true
  comm -13 "$work/want" "$work/have" >"$work/remove"
  comm -23 "$work/want" "$work/have" >"$work/add"
  if [ -s "$work/remove" ]; then
    firewall-cmd --quiet --permanent --ipset="cloudflare$family" --remove-entries-from-file="$work/remove"
    changed=1
  fi
  if [ -s "$work/add" ]; then
    firewall-cmd --quiet --permanent --ipset="cloudflare$family" --add-entries-from-file="$work/add"
    changed=1
  fi
done
if [ "$changed" = 1 ]; then
  firewall-cmd --quiet --reload
  log "the IP ranges of Cloudflare were updated"
fi
SCRIPT
chmod 0700 "$LIB/cloudflare-ips"

if systemctl is-active --quiet firewalld; then
  if [ "$CLOUDFLARE_ONLY" = 1 ]; then
    firewall-cmd --permanent --get-ipsets | grep -qw cloudflare4 ||
      firewall-cmd --quiet --permanent --new-ipset=cloudflare4 --type=hash:net --option=family=inet
    firewall-cmd --permanent --get-ipsets | grep -qw cloudflare6 ||
      firewall-cmd --quiet --permanent --new-ipset=cloudflare6 --type=hash:net --option=family=inet6
    firewall-cmd --permanent --get-zones | grep -qw cloudflare ||
      firewall-cmd --quiet --permanent --new-zone=cloudflare
    for source in ipset:cloudflare4 ipset:cloudflare6; do
      firewall-cmd --permanent --zone=cloudflare --query-source="$source" >/dev/null ||
        firewall-cmd --quiet --permanent --zone=cloudflare --add-source="$source"
    done
    firewall-cmd --permanent --zone=cloudflare --query-port="$API_PORT/tcp" >/dev/null ||
      firewall-cmd --quiet --permanent --zone=cloudflare --add-port="$API_PORT/tcp"
    # Not from anywhere else (an install before this one opened it in the default zone)
    if firewall-cmd --permanent --query-port="$API_PORT/tcp" >/dev/null; then
      firewall-cmd --quiet --permanent --remove-port="$API_PORT/tcp"
    fi
    firewall-cmd --quiet --reload
    # Without the ranges the API is closed to Cloudflare too: stop here rather than go on
    "$LIB/cloudflare-ips" >/dev/null ||
      die "the IP ranges of Cloudflare could not be read: see journalctl -t decisao-firewall"
    cat >/etc/cron.d/decisao-cloudflare-ips <<CRON
# The IP ranges of Cloudflare in firewalld, weekly ($LIB/cloudflare-ips); journalctl -t decisao-firewall
SHELL=/bin/sh
PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin
23 4 * * 1 root $LIB/cloudflare-ips >/dev/null 2>&1
CRON
    chmod 0644 /etc/cron.d/decisao-cloudflare-ips
  else
    firewall-cmd --permanent --query-port="$API_PORT/tcp" >/dev/null ||
      firewall-cmd --quiet --permanent --add-port="$API_PORT/tcp"
    if firewall-cmd --permanent --get-zones | grep -qw cloudflare &&
      firewall-cmd --permanent --zone=cloudflare --query-port="$API_PORT/tcp" >/dev/null; then
      firewall-cmd --quiet --permanent --zone=cloudflare --remove-port="$API_PORT/tcp"
    fi
    rm -f /etc/cron.d/decisao-cloudflare-ips
    firewall-cmd --quiet --reload
  fi
fi
supervisorctl reread >/dev/null
pending=""
grep -q CHANGE_ME "$ETC/api.env" && pending="$ETC/api.env"
for f in origin.pem origin-key.pem origin-pull-ca.pem; do
  # Only the files api.env still points at
  if grep -q "$ETC/tls/$f" "$ETC/api.env" && [ ! -f "$ETC/tls/$f" ]; then
    pending="$pending $ETC/tls/$f"
  fi
done
if [ -n "$pending" ]; then
  # Not started half configured: the API would fail and supervisor retry in a loop
  supervisorctl stop decisao-api >/dev/null 2>&1 || true
  sed -i 's/^autostart=true/autostart=false/' /etc/supervisord.d/decisao-api.ini
  supervisorctl update >/dev/null
  cat <<EOF

Installed, but the API is not started yet. Still to do:
  - fill in:$pending
    (the TLS files from Cloudflare: SSL/TLS > Origin Server; chown root:$APP_USER and chmod 0640)
  - fill in $ETC/backup.env (a bucket for the backups)
Then run this script again with the same binary.
EOF
  exit 0
fi
supervisorctl update >/dev/null
if [ "$updated" = 1 ]; then
  supervisorctl restart decisao-api >/dev/null
else
  supervisorctl start decisao-api >/dev/null 2>&1 || true
fi

# Ready: the first start migrates the database
scheme=http
grep -q "^TLS_CERT_FILE='.\+'" "$ETC/api.env" && scheme=https
for _ in $(seq 1 60); do
  if curl -fsk "$scheme://localhost:$API_PORT/health/ready" >/dev/null 2>&1; then
    say "The API answers on $scheme://localhost:$API_PORT ($(supervisorctl status decisao-api | awk '{print $2}'))"
    grep -q CHANGE_ME "$ETC/backup.env" && echo "Backups are off until $ETC/backup.env is filled in."
    exit 0
  fi
  sleep 2
done
die "the API did not get ready in 2 minutes: tail -n 50 $LOG/api.log"

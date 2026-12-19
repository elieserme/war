#!/usr/bin/env bash
# Run as postgres in a disposable, network-disabled postgres:18 container.
set -euo pipefail
umask 077
[[ "$(id -un)" == postgres && "$(postgres -V)" == *" 18."* ]]
work=$(mktemp -d)
cd "$work"
export PGHOST="$work" PGDATABASE=postgres PGUSER=postgres
mkdir archive objects saved
initdb -D source --auth-local=trust --auth-host=reject >/dev/null
cat >>source/postgresql.conf <<EOF
listen_addresses = ''
unix_socket_directories = '$work'
archive_mode = on
archive_command = 'test ! -f $work/archive/%f && cp %p $work/archive/%f'
EOF
sql() { psql -XqAt -v ON_ERROR_STOP=1 "$@"; }
pg_ctl -D source -l source.log -w start
sql <<'SQL'
CREATE ROLE fixture_reader NOLOGIN;
CREATE TABLE manifest (id integer PRIMARY KEY, digest text NOT NULL);
GRANT SELECT ON manifest TO fixture_reader;
SQL
pg_basebackup -D base -X stream --checkpoint=fast
printf 'synthetic attachment\n' > objects/1
digest=$(sha256sum objects/1 | cut -d' ' -f1)
cp objects/1 saved/
sql -v digest="$digest" <<'SQL'
INSERT INTO manifest VALUES (1, :'digest');
SELECT pg_create_restore_point('before_change');
SQL
cut=$(date +%s%3N)
sql -c "UPDATE manifest SET digest = 'invalid' WHERE id = 1"
[[ $(sql -c 'SELECT digest FROM manifest') == invalid ]]
segment=$(sql -c 'SELECT pg_walfile_name(pg_switch_wal())')
[[ $segment =~ ^[A-F0-9]{24}$ ]]
for i in {1..60}; do
    [[ -f source/pg_wal/archive_status/$segment.done ]] && break
    sleep 1
done
test -f "source/pg_wal/archive_status/$segment.done"
test -s "archive/$segment"
incident=$(date +%s%3N)
pg_ctl -D source -m immediate -w stop
mv source unavailable
mv objects unavailable-objects
pg_verifybackup base
cp -a base restored
cat >>restored/postgresql.conf <<EOF
archive_mode = off
restore_command = 'cp $work/archive/%f %p && echo %f >> $work/replayed'
recovery_target_name = 'before_change'
recovery_target_action = 'promote'
EOF
touch restored/recovery.signal
pg_ctl -D restored -l recovery.log -w start || { tail -20 recovery.log; exit 1; }
# The server can accept read-only connections before promotion.
for i in {1..60}; do
    if [[ $(sql -c 'SELECT pg_is_in_recovery()' 2>/dev/null) == f ]]; then break; fi
    sleep 1
done
[[ $(sql -c 'SELECT pg_is_in_recovery()') == f ]] || { tail -20 recovery.log; exit 1; }
grep -Fx "$segment" replayed
[[ $(sql -c "SELECT has_table_privilege('fixture_reader','manifest','UPDATE')") == f ]]
reference=$(sql -c 'SET ROLE fixture_reader; SELECT id,digest FROM manifest')
[[ $reference == "1|$digest" ]]
cp -a saved objects
matches() {
    [[ -f objects/1 && "1|$(sha256sum objects/1 | cut -d' ' -f1)" == "$reference" ]]
}
matches
ready=$(date +%s%3N)
mv objects/1 objects/missing
if matches; then exit 1; fi
printf 'damaged\n' > objects/1
if matches; then exit 1; fi
mv objects/missing objects/1
matches
pg_ctl -D restored -w stop
mv "archive/$segment" missing-wal
cp -a base incomplete
cp restored/postgresql.conf incomplete/
touch incomplete/recovery.signal
if timeout 30 postgres -D incomplete > incomplete.log 2>&1; then
    echo "Unexpected recovery without required WAL" >&2
    exit 1
fi
grep -F 'recovery ended before configured recovery target was reached' incomplete.log >/dev/null
echo "Verified restore point, role and object. Cut age: $((incident-cut)) ms. Recovery: $((ready-incident)) ms."

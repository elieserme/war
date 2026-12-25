#!/usr/bin/env bash
set -euo pipefail
umask 077
mode=${1:?Use go or previous}
case "$mode" in go|previous) ;; *) exit 2 ;; esac
reference=$(realpath "${2:?Reference executable}")
current=$(realpath "${3:?Current Core executable}")
load=$(realpath "${4:?load2 executable}")
out=$(realpath -m "${5:?New output directory}")
phases=(reads writes)
options=()
case ${6:-full} in
    full) ;;
    catalog) phases=(catalog) ;;
    profile)
        [[ $mode == previous ]] || exit 2
        phases=(profile)
        options=(-c shared_preload_libraries=pg_stat_statements -c pg_stat_statements.track_planning=on)
        ;;
    *) exit 2 ;;
esac
mkdir "$out"
cd "$(dirname "$0")/../.."
tmp=$(mktemp -d)
pids=()
cleanup() {
    for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
    wait || true
    if [[ -n ${pg:-} ]]; then podman stop "$pg" >/dev/null; fi
    rm -f "$tmp"/{key,pub,go.log,previous.log,core.log,init.log}
    rmdir "$tmp"
}
trap cleanup EXIT

start_api() {
    local bin=$1 log=$2
    (cd "$(dirname "$bin")"; exec "$bin") >"$tmp/$log.log" 2>&1 &
    local pid=$!
    pids+=("$pid")
    for _ in {1..60}; do
        kill -0 "$pid" || return 1
        if curl -fs "http://127.0.0.1:$PORT/health/ready" >/dev/null; then return 0; fi
        sleep .4
    done
    return 1
}

export MAIL_MOCK=true STORAGE_BACKEND=memory JOBS_ENABLED=false EXTERNAL_LOOKUPS_ENABLED=false
export PGHOST=127.0.0.1 PGUSER=postgres
export JWT_PRIVATE_KEY_LOCATION=$tmp/key JWT_PUBLIC_KEY_LOCATION=$tmp/pub
for phase in "${phases[@]}"; do
    PGPASSWORD=$(openssl rand -hex 20)
    export PGPASSWORD
    pg=$(podman run -d --rm -p 127.0.0.1::5432 -e POSTGRES_PASSWORD="$PGPASSWORD" docker.io/library/postgres:18-alpine "${options[@]}")
    PGPORT=$(podman port "$pg" 5432/tcp | cut -d: -f2)
    export PGPORT
    for _ in {1..60}; do pg_isready -q -d postgres && break; sleep 1; done
    psql -XAt -d postgres -c 'select version()'
    openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$tmp/key" 2>/dev/null
    openssl pkey -in "$tmp/key" -pubout -out "$tmp/pub"
    ports=()
    for db in "$mode" core; do
        createdb "$db"
        psql -Xq -v ON_ERROR_STOP=1 -d "$db" -f core/docker/local-access.sql
        PORT=$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])')
        ports+=("$PORT")
        export PORT DATABASE_URL="postgres://core_app:core_local@127.0.0.1:$PGPORT/$db"
        if [[ $db == go ]]; then
            psql -Xq -v ON_ERROR_STOP=1 -d go -f archive/api/db/prelude.sql -f archive/api/db/schema.sql
            sed -n '/^var Permissions = /,/^}/p' archive/api/internal/auth/catalog/catalog.go |
                sed -n 's/^\s*{\(.*\)},$/\1/p' | sed 's/", "/","/g' |
                psql -Xq -v ON_ERROR_STOP=1 -d go -c "COPY permission(code,module,description) FROM STDIN CSV"
            psql -Xq -v ON_ERROR_STOP=1 -d go -c "insert into plan(id,code,name,price,is_default,created_at) values(gen_random_uuid(),'standard','Standard',0,true,now())"
            MIGRATE_AT_START=false start_api "$reference" go
        else
            export CORE_MIGRATIONS_CONNECTION="Host=127.0.0.1;Port=$PGPORT;Database=$db;Username=postgres;Password=$PGPASSWORD"
            if [[ $db == previous ]]; then
                # Only the current Core provisions the disposable database.
                start_api "$current" init
                kill "${pids[0]}"
                wait "${pids[0]}" || true
                pids=()
                start_api "$reference" previous
                grep -q 'Applied 0 database migration' "$tmp/previous.log"
            else
                start_api "$current" core
            fi
        fi
    done
    if [[ $phase == profile ]]; then
        psql -Xq -v ON_ERROR_STOP=1 -d postgres -c 'CREATE EXTENSION pg_stat_statements'
        python3 -Bu bench/go-core/catalog_profile.py "$out" "${ports[@]}" "${pids[@]}"
    else
        python3 -Bu bench/go-core/measure.py "$phase" "$mode" "$load" "$out" "${ports[@]}" "${pids[@]}"
    fi
    for pid in "${pids[@]}"; do kill "$pid"; done
    wait || true
    pids=()
    podman stop "$pg" >/dev/null
    pg=
done

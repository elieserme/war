#!/usr/bin/env bash
set -euo pipefail
umask 077
cd "$(dirname "$0")/../../.."
before=$(realpath "${1:?Pass the previous native binary}")
after=$(realpath "${2:?Pass the current native binary}")
mode=${3:?Pass shared or limited}
case "$mode" in
    shared) quota=() ;;
    limited) quota=(--cpu-period=10000 --cpu-quota=10000) ;;
    *) exit 2 ;;
esac
tmp=$(mktemp -d)
pids=()
cleanup() {
    for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
    wait || true
    if [[ -n ${pg:-} ]]; then podman stop "$pg" >/dev/null; fi
    rm -rf -- "$tmp"
}
trap cleanup EXIT
PGPASSWORD=$(openssl rand -hex 20)
export PGHOST=127.0.0.1 PGUSER=postgres PGPASSWORD
pg=$(podman run --rm -d "${quota[@]}" -p 127.0.0.1::5432 -e POSTGRES_PASSWORD="$PGPASSWORD" \
    docker.io/library/postgres:18-alpine -c shared_preload_libraries=pg_stat_statements)
PGPORT=$(podman port "$pg" 5432/tcp | cut -d: -f2)
export PGPORT
for _ in {1..60}; do pg_isready -q -d postgres && break; sleep 1; done
pid=$(podman inspect -f '{{.State.Pid}}' "$pg")
group="/sys/fs/cgroup$(cut -d: -f3 "/proc/$pid/cgroup")"
test -r "$group/cpu.stat"
if [[ $mode == limited ]]; then grep -qx '10000 10000' "$group/cpu.max"; fi
createdb saturation
export PGDATABASE=saturation
psql -Xq -v ON_ERROR_STOP=1 -f core/docker/local-access.sql
if [[ ${BENCH_CONTROL:-} == settlement ]]; then
    psql -Xq -v ON_ERROR_STOP=1 -c "alter database saturation set pg_stat_statements.track_planning = on"
fi
export MAIL_MOCK=true STORAGE_BACKEND=memory JOBS_ENABLED=false EXTERNAL_LOOKUPS_ENABLED=false
export DATABASE_MAX_CONNECTIONS=20 JWT_PRIVATE_KEY_LOCATION=$tmp/key JWT_PUBLIC_KEY_LOCATION=$tmp/pub
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$tmp/key" 2>/dev/null
openssl pkey -in "$tmp/key" -pubout -out "$tmp/pub"
export DATABASE_URL="postgres://core_app:core_local@127.0.0.1:$PGPORT/$PGDATABASE"
export CORE_MIGRATIONS_CONNECTION="Host=127.0.0.1;Port=$PGPORT;Database=$PGDATABASE;Username=postgres;Password=$PGPASSWORD"
ports=()
for bin in "$before" "$after"; do
    PORT=$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])')
    export PORT
    ports+=("$PORT")
    (cd "$(dirname "$bin")"; exec "$bin") >"$tmp/$PORT.log" 2>&1 &
    pids+=("$!")
    for _ in {1..60}; do
        kill -0 "${pids[-1]}" || { grep -E "Exception|ERROR" "$tmp/$PORT.log" | cut -c1-130 >&2; exit 1; }
        curl -fs "http://127.0.0.1:$PORT/health/ready" >/dev/null && break
        sleep .4
    done
    curl -fs "http://127.0.0.1:$PORT/health/ready" >/dev/null
done
psql -Xq -v ON_ERROR_STOP=1 -c "create extension pg_stat_statements"
case ${BENCH_CONTROL:-} in
    settlement)
        node bench/mapper/finance/measure.mjs "${ports[@]}"
        exit
        ;;
    print|finance)
        node "bench/mapper/$BENCH_CONTROL/measure.mjs" "${ports[@]}"
        exit
        ;;
esac
if [[ ${BENCH_CONTROL:-} == search-scale ]]; then
    node bench/access/search/scale.mjs "${ports[@]}"
    exit
fi
node bench/access/saturation/load.mjs "$mode" "$group" "$(getconf CLK_TCK)" "${ports[@]}" "${pids[@]}"

#!/usr/bin/env bash
set -euo pipefail
umask 077
cd "$(dirname "$0")/../../.."
before=$(realpath "${1:?Pass the previous native binary}")
after=$(realpath "${2:?Pass the current native binary}")
pg_quota=10000
if [[ ${SYNC_MIX:-0} == 1 ]]; then
    [[ ${SYNC_FIXED:-0} == 1 ]] || exit 2
    pg_quota=30000
fi
mode=${3:?Pass shared or limited}
case "$mode" in
    shared) quota=() ;;
    limited) quota=(--cpu-period=10000 --cpu-quota="$pg_quota") ;;
    *) exit 2 ;;
esac
api_prefix=()
client_prefix=()
if [[ ${SYNC_FIXED:-0} == 1 ]]; then
    [[ ${BENCH_CONTROL:-} == sync-company && $mode == limited ]] || exit 2
    api_prefix=(taskset -c 2)
    client_prefix=(taskset -c 1)
fi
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
bins=("$before" "$after")
pools=(20 20)
pg_options=()
if [[ ${BENCH_CONTROL:-} == search-count ]]; then
    [[ "$before" == "$after" ]] || exit 2
    bins=("$before" "$before" "$before" "$before")
    pools=(20 20 20 20)
    strategies=(baseline auto batch-custom batch-auto)
    pg_options=(-c pg_stat_statements.track_planning=on)
fi
if [[ ${SYNC_COMPARE:-0} == 1 ]]; then
    [[ ${SYNC_MIX:-0} == 1 && -z ${SYNC_CPU_RUN:-} && "$before" != "$after" ]] || exit 2
    bins=("$before" "$after" "$before" "$after")
    pools=(20 20 20 20)
    masks=(2 2 2-3 2-3)
elif [[ ${BENCH_CONTROL:-} == catalog-load || ${BENCH_CONTROL:-} == sync-company ]]; then
    [[ "$before" == "$after" ]] || exit 2
    bins=("$before")
fi
if [[ -n ${SYNC_CPU_RUN:-} ]]; then
    [[ ${SYNC_MIX:-0} == 1 && $SYNC_CPU_RUN =~ ^[012]$ ]] || exit 2
    bins=("$before" "$before" "$before")
    pools=(20 20 20)
    masks=(2 2-3 0,2-3,5)
fi
if [[ ${BENCH_CONTROL:-} == pool ]]; then
    [[ "$before" == "$after" ]] || { echo "Pool comparisons require the same binary" >&2; exit 2; }
    bins=("$before" "$before" "$before" "$before")
    pools=(10 20 32 40)
    pg_options=(-c max_connections=150)
fi
pg=$(podman run --rm -d "${quota[@]}" -p 127.0.0.1::5432 -e POSTGRES_PASSWORD="$PGPASSWORD" \
    docker.io/library/postgres:18-alpine -c shared_preload_libraries=pg_stat_statements "${pg_options[@]}")
PGPORT=$(podman port "$pg" 5432/tcp | cut -d: -f2)
export PGPORT
for _ in {1..60}; do pg_isready -q -d postgres && break; sleep 1; done
pid=$(podman inspect -f '{{.State.Pid}}' "$pg")
group="/sys/fs/cgroup$(cut -d: -f3 "/proc/$pid/cgroup")"
test -r "$group/cpu.stat"
if [[ ${SYNC_FIXED:-0} == 1 ]]; then
    export SYNC_PG_STAT="$group/cpu.stat"
fi
if [[ $mode == limited ]]; then grep -qx "$pg_quota 10000" "$group/cpu.max"; fi
createdb saturation
export PGDATABASE=saturation
psql -Xq -v ON_ERROR_STOP=1 -f core/docker/local-access.sql
case ${BENCH_CONTROL:-} in
    product-scope|scope-queries|sync-company|sync-batch|sync-profile|catalog-load|catalog-profile|settlement|color-timing|membership-timing|pool|membership-sql)
        psql -Xq -v ON_ERROR_STOP=1 -c "alter database saturation set pg_stat_statements.track_planning = on"
        ;;
esac
export MAIL_MOCK=true STORAGE_BACKEND=memory JOBS_ENABLED=false EXTERNAL_LOOKUPS_ENABLED=false
export JWT_PRIVATE_KEY_LOCATION=$tmp/key JWT_PUBLIC_KEY_LOCATION=$tmp/pub
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$tmp/key" 2>/dev/null
openssl pkey -in "$tmp/key" -pubout -out "$tmp/pub"
export DATABASE_URL="postgres://core_app:core_local@127.0.0.1:$PGPORT/$PGDATABASE"
export CORE_MIGRATIONS_CONNECTION="Host=127.0.0.1;Port=$PGPORT;Database=$PGDATABASE;Username=postgres;Password=$PGPASSWORD"
ports=()
metrics=()
for bin in "${bins[@]}"; do
    if [[ ${BENCH_CONTROL:-} == search-count ]]; then
        export BENCH_COUNT=${strategies[${#ports[@]}]}
    fi
    export DATABASE_MAX_CONNECTIONS=${pools[${#ports[@]}]}
    PORT=$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])')
    export PORT
    if [[ ${BENCH_CONTROL:-} == catalog-profile && ${CATALOG_BALANCED:-} == 1 ]]; then
        METRICS_ADDR=$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print("127.0.0.1:" + str(s.getsockname()[1]))')
        export METRICS_ADDR
        metrics+=("$METRICS_ADDR")
    fi
    if [[ -n ${SYNC_CPU_RUN:-} || ${SYNC_COMPARE:-0} == 1 ]]; then
        api_prefix=(taskset -c "${masks[${#ports[@]}]}")
    fi
    ports+=("$PORT")
    (cd "$(dirname "$bin")"; exec "${api_prefix[@]}" "$bin") >"$tmp/$PORT.log" 2>&1 &
    pids+=("$!")
    for _ in {1..60}; do
        kill -0 "${pids[-1]}" || { grep -E "Exception|ERROR" "$tmp/$PORT.log" | cut -c1-130 >&2; exit 1; }
        curl -fs "http://127.0.0.1:$PORT/health/ready" >/dev/null && break
        sleep .4
    done
    curl -fs "http://127.0.0.1:$PORT/health/ready" >/dev/null
done
if [[ ${SYNC_FIXED:-0} == 1 ]]; then
    grep -Eq '^Cpus_allowed_list:[[:space:]]+2$' "/proc/${pids[0]}/status"
    if [[ -n ${SYNC_CPU_RUN:-} || ${SYNC_COMPARE:-0} == 1 ]]; then
        for i in "${!masks[@]}"; do
            [[ $(awk '/^Cpus_allowed_list:/ {print $2}' "/proc/${pids[i]}/status") == "${masks[i]}" ]]
        done
        export SYNC_API_PIDS="${pids[*]}"
    fi
    export SYNC_API_PID="${pids[0]}" SYNC_TICKS="$(getconf CLK_TCK)"
fi
psql -Xq -v ON_ERROR_STOP=1 -c "create extension pg_stat_statements"
case ${BENCH_CONTROL:-} in
    product-scope)
        node bench/rls/products/measure.mjs "${ports[@]}"
        exit
        ;;
    brand-scope)
        node bench/rls/brands/measure.mjs "${ports[@]}"
        exit
        ;;
    contract-scope)
        node bench/rls/contracts/measure.mjs "${ports[@]}"
        exit
        ;;
    short-plans|short-search)
        node "bench/access/search/short/$BENCH_CONTROL.mjs" "${ports[@]}"
        exit
        ;;
    search-count)
        COUNT_FILE="$tmp/window.jsonl" node bench/access/search/count/measure.mjs "${ports[@]}" "${pids[@]}"
        exit
        ;;
    membership-sql)
        node bench/rls/pool/probe.mjs "${ports[0]}"
        exit
        ;;
    pool)
        node bench/rls/pool/measure.mjs "$group" "$(getconf CLK_TCK)" "${ports[@]}" "${pids[@]}"
        exit
        ;;
    membership-timing)
        node bench/rls/membership/measure.mjs "${ports[@]}"
        exit
        ;;
    color-timing)
        node bench/rls/timing/measure.mjs "${ports[@]}"
        exit
        ;;
    product-scope|scope-queries|sync-company|sync-batch|sync-profile)
        "${client_prefix[@]}" node bench/rls/catalog/load/measure.mjs "${ports[@]}"
        exit
        ;;
    catalog-load)
        node bench/rls/catalog/load/measure.mjs "${ports[0]}"
        exit
        ;;
    catalog-profile|catalog-scope)
        node bench/rls/catalog/measure.mjs "${ports[@]}" "${metrics[@]}"
        exit
        ;;
    color-pilot)
        node bench/rls/pilot.mjs "${ports[@]}"
        exit
        ;;
    isolation)
        node bench/rls/probe.mjs "${ports[0]}"
        exit
        ;;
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

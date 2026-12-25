#!/usr/bin/env bash
set -euo pipefail
umask 077
cd "$(dirname "$0")/../.."
before=$(realpath "${1:?baseline binary}")
after=$(realpath "${2:?candidate binary}")
out=$(realpath -m "${3:?new results directory}")
mkdir "$out"
engine=${CONTAINER_ENGINE:-podman}
tmp=$(mktemp -d)
pids=()
export PGHOST=127.0.0.1 PGUSER=postgres
PGPASSWORD=$(openssl rand -hex 20)
export PGPASSWORD
pg=$("$engine" run --rm -d -p 127.0.0.1::5432 -e POSTGRES_PASSWORD="$PGPASSWORD" docker.io/library/postgres:18-alpine)
cleanup() {
    for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
    wait || true
    "$engine" stop "$pg" >/dev/null
    rm -f "$tmp"/{key,pub,before.log,after.log}
    rmdir "$tmp"
}
trap cleanup EXIT
PGPORT=$("$engine" port "$pg" 5432/tcp | cut -d: -f2)
export PGPORT
for _ in {1..60}; do pg_isready -q -d postgres && break; sleep 1; done
export MAIL_MOCK=true STORAGE_BACKEND=memory JOBS_ENABLED=false EXTERNAL_LOOKUPS_ENABLED=false
export JWT_PRIVATE_KEY_LOCATION=$tmp/key JWT_PUBLIC_KEY_LOCATION=$tmp/pub
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$tmp/key" 2>/dev/null
openssl pkey -in "$tmp/key" -pubout -out "$tmp/pub"
declare -A ports processes
order=(before after)
if [[ ${START_CANDIDATE_FIRST:-0} == 1 ]]; then order=(after before); fi
printf '%s\n' "${order[@]}" >"$out/start-order.txt"
for db in "${order[@]}"; do
    createdb "$db"
    psql -Xq -v ON_ERROR_STOP=1 -d "$db" -f core/docker/local-access.sql
    PORT=$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])')
    ports[$db]=$PORT
    export PORT DATABASE_URL="postgres://core_app:core_local@127.0.0.1:$PGPORT/$db"
    export CORE_MIGRATIONS_CONNECTION="Host=127.0.0.1;Port=$PGPORT;Database=$db;Username=postgres;Password=$PGPASSWORD"
    bin=${!db}
    (cd "$(dirname "$bin")"; exec "$bin") >"$tmp/$db.log" 2>&1 &
    pids+=("$!")
    processes[$db]=${pids[-1]}
    for _ in {1..80}; do
        kill -0 "${pids[-1]}"
        curl -fs "http://127.0.0.1:$PORT/health/ready" >/dev/null && break
        sleep .4
    done
    curl -fs "http://127.0.0.1:$PORT/health/ready" >/dev/null
    for table in color cost_center service_order_question contract_template brand brand_model unit product_category product; do
        psql -Xq -v ON_ERROR_STOP=1 -d "$db" -c "alter table public.$table enable row level security, force row level security"
    done
done
python3 -Bu bench/checkouts/measure.py "${ports[before]}" "${ports[after]}" "${processes[before]}" "${processes[after]}" >"$out/results.jsonl"
for db in before after; do
    psql -XqAt -v ON_ERROR_STOP=1 -d "$db" -f bench/ef/verify-core.sql -f bench/checkouts/check.sql >"$out/$db.txt"
done
diff -u "$out"/{before,after}.txt
python3 -B bench/checkouts/summary.py "$out"

#!/usr/bin/env bash
# All DDL and synthetic requests target only the temporary container and local child APIs.
set -euo pipefail
cd "$(dirname "$0")/../.."
engine=${CONTAINER_ENGINE:-podman}
api=$PWD/core/src/Decisao.Core.Api/bin/Release/net11.0
if [[ ${1:-sales} != sequence && ${1:-sales} != mapper ]]; then test -f "$api/Decisao.Core.Api.dll"; fi
tmp=$(mktemp -d)
pids=()
cleanup() {
    for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
    wait || true
    if [[ -n ${pg:-} ]]; then "$engine" stop "$pg" >/dev/null; fi
    rm -rf -- "$tmp"
}
trap cleanup EXIT
PGPASSWORD=$(openssl rand -hex 20)
export PGHOST=127.0.0.1 PGUSER=postgres PGPASSWORD
pg_args=()
if [[ ${SCENARIO:-} == probe && ${1:-} == sequence ]]; then
    pg_args=(-c track_commit_timestamp=on)
elif [[ ${SCENARIO:-} == planning && ${1:-} == sequence ]]; then
    pg_args=(-c pg_stat_statements.track_planning=on)
elif [[ ${SCENARIO:-} == triggers && ${1:-} == sequence ]]; then
    pg_args=(-c session_preload_libraries=auto_explain -c auto_explain.log_analyze=on
        -c auto_explain.log_triggers=on -c auto_explain.log_format=json -c auto_explain.log_parameter_max_length=0
        -c logging_collector=on -c log_destination=jsonlog -c log_directory=/tmp -c log_filename=sales.log)
fi
pg=$("$engine" run -d --rm -p 127.0.0.1::5432 -e POSTGRES_PASSWORD="$PGPASSWORD" docker.io/library/postgres:18-alpine \
    -c shared_preload_libraries=pg_stat_statements -c autovacuum=off -c max_wal_size=4GB -c checkpoint_timeout=30min "${pg_args[@]}")
PGPORT=$("$engine" port "$pg" 5432/tcp | cut -d: -f2)
export PGPORT
for _ in {1..60}; do pg_isready -q -d postgres && break; sleep 1; done
psql -XAt -d postgres -c 'select version()' >&2
export MAIL_MOCK=true STORAGE_BACKEND=memory JOBS_ENABLED=false EXTERNAL_LOOKUPS_ENABLED=false
export JWT_PRIVATE_KEY_LOCATION=$tmp/key JWT_PUBLIC_KEY_LOCATION=$tmp/pub
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$tmp/key" 2>/dev/null
openssl pkey -in "$tmp/key" -pubout -out "$tmp/pub"
case ${1:-sales} in
    mapper)
        port=18432
        databases=(mapper)
        for mode in direct mapper; do test -x "${2:?Pass the native builds directory}/out-$mode/Decisao.Core.Api"; done
        ;;
    sequence)
        port=18428
        databases=(options)
        for mode in before number final; do test -x "${2:?Pass the native builds directory}/$mode/Decisao.Core.Api"; done
        ;;
    options)
        port=18428
        databases=(options)
        api=${2:?Pass the benchmark build directory}
        test -f "$api/Decisao.Core.Api.dll"
        ;;
    batch)
        port=18421
        databases=(baseline batch)
        if [[ ${REVERSE_BATCH:-0} == 1 ]]; then databases=(batch baseline); fi
        ;;
    sales) port=18421; databases=(baseline composite diagnostic) ;;
    codecs)
        port=18421
        databases=(pglz lz4)
        if [[ ${REVERSE_CODECS:-0} == 1 ]]; then databases=(lz4 pglz); fi
        ;;
    compression) port=18427; databases=(compression) ;;
    trash) port=18424; databases=(trash) ;;
    trash-http) port=18425; databases=(trash_http); test -f "${2:?Pass the baseline build directory}/Decisao.Core.Api.dll" ;;
    *) exit 2 ;;
esac
native=0
start_api() {
    (
        cd "$1"
        if [[ $native == 1 ]]; then exec ./Decisao.Core.Api; fi
        exec dotnet Decisao.Core.Api.dll
    ) >"$tmp/$port.log" 2>&1 &
    local pid=$!
    pids+=("$pid")
    for _ in {1..60}; do
        kill -0 "$pid" || { grep -E "Exception|ERROR|failed" "$tmp/$port.log" | head -4 >&2; return 1; }
        curl -fs "http://127.0.0.1:$port/health/ready" >/dev/null && break
        sleep 1
    done
    kill -0 "$pid"
    curl -fs "http://127.0.0.1:$port/health/ready" >/dev/null
}
for db in "${databases[@]}"; do
    createdb "$db"
    psql -Xq -v ON_ERROR_STOP=1 -d "$db" -f core/docker/local-access.sql
    export PORT=$port DATABASE_URL="postgres://core_app:core_local@127.0.0.1:$PGPORT/$db"
    export CORE_MIGRATIONS_CONNECTION="Host=127.0.0.1;Port=$PGPORT;Database=$db;Username=postgres;Password=$PGPASSWORD"
    if [[ $db == mapper ]]; then
        native=1
        export PGDATABASE=$db
        modes=(direct mapper)
        if [[ ${REVERSE_MAPPER:-0} == 1 ]]; then modes=(mapper direct); fi
        for mode in "${modes[@]}"; do
            export PORT=$port
            start_api "$2/out-$mode"
            ((port+=1))
        done
        python3 -B bench/mapper/measure.py "${modes[@]}" || {
            grep -hE 'Exception:|ERROR:' "$tmp"/*.log | cut -c1-160 | tail -5 >&2
            exit 1
        }
        exit
    fi
    if [[ $db == options ]]; then
        export PGDATABASE=$db
        if [[ $1 == sequence ]]; then
            native=1
            modes=(before number final)
            if [[ ${SCENARIO:-} == planning ]]; then
                case ${SEED_MODE:-before} in
                    before) ;;
                    number) modes=(number final before) ;;
                    final) modes=(final before number) ;;
                    *) exit 2 ;;
                esac
            fi
            export BENCH_MODES="${modes[*]}"
            for mode in "${modes[@]}"; do
                export PORT=$port
                start_api "$2/$mode"
                ((port+=1))
            done
        else
            for mode in base items balances combined; do
                export BENCH_ITEMS=0 BENCH_BALANCES=0 PORT=$port
                if [[ $mode == items || $mode == combined ]]; then export BENCH_ITEMS=1; fi
                if [[ $mode == balances || $mode == combined ]]; then export BENCH_BALANCES=1; fi
                start_api "$api"
                ((port+=1))
            done
        fi
        psql -Xq -v ON_ERROR_STOP=1 -c 'create extension pg_stat_statements'
        psql -Xq -v ON_ERROR_STOP=1 -c "update plan set max_users=4 where is_default"
        if [[ $native == 1 && ${SCENARIO:-} == probe ]]; then
            psql -Xq -v ON_ERROR_STOP=1 -f bench/sales/options/sequence-probe.sql
        fi
        NATIVE_BENCH=$native python3 -B bench/sales/options/measure.py
        if [[ $native == 1 && ${SCENARIO:-} == triggers ]]; then
            "$engine" exec "$pg" cat /tmp/sales.json | python3 -B bench/sales/options/triggers.py
        fi
        if [[ $native == 1 && ( ${SCENARIO:-single} == single || ${SCENARIO:-} == concurrent ) ]]; then
            psql -XqAt -v ON_ERROR_STOP=1 -f bench/sales/options/distribution.sql
        fi
        if [[ ${SCENARIO:-single} == single ]]; then
            psql -XqAt -v ON_ERROR_STOP=1 -f bench/sales/options/indexes.sql
        fi
        exit
    fi
    start_api "$api"
    if [[ $db == compression ]]; then
        export PGDATABASE=$db
        python3 -B bench/audit/seed_compression.py
        psql -XqAt -v ON_ERROR_STOP=1 -f bench/audit/compression.sql
        psql -XqAt -v ON_ERROR_STOP=1 -f bench/audit/delta.sql
        exit
    fi
    if [[ $db == trash_http ]]; then
        ((port+=1))
        export PORT=$port
        start_api "$2"
        PGDATABASE=$db python3 -B bench/audit/trash_http.py
        exit
    fi
    if [[ $db == trash ]]; then
        psql -XqAt -v ON_ERROR_STOP=1 -d "$db" -f bench/audit/trash.sql
        exit
    fi
    psql -Xq -v ON_ERROR_STOP=1 -d "$db" -c 'create extension pg_stat_statements'
    if [[ $db == pglz || $db == lz4 ]]; then
        psql -Xq -v ON_ERROR_STOP=1 -d "$db" -c "alter table audit_record alter column data set compression $db"
    elif [[ $db != batch ]]; then
        # Reproduce the original row trigger only in disposable comparison databases.
        psql -Xq -v ON_ERROR_STOP=1 -d "$db" <<'SQL'
begin;
drop trigger log_insert on public.stock_movement;
drop trigger log_write on public.stock_movement;
create trigger log_write after insert or delete or update on public.stock_movement
    for each row execute function public.core_audit_write('StockMovement');
commit;
SQL
    fi
    ((port+=1))
done
if [[ ${1:-sales} == batch || ${1:-sales} == codecs ]]; then
    python3 -B bench/audit/measure.py "$1"
    exit
fi
psql -Xq -v ON_ERROR_STOP=1 -d composite -c 'alter table audit_logs drop constraint fk_audit_logs_company'
psql -Xq -v ON_ERROR_STOP=1 -d diagnostic <<'SQL'
select format('alter table %s disable trigger %I', tgrelid::regclass, tgname)
from pg_trigger where tgfoid = 'public.core_audit_write()'::regprocedure
\gexec
SQL
python3 -B bench/audit/measure.py

#!/usr/bin/env bash
set -euo pipefail
umask 077
cd "$(dirname "$0")/../.."
work=$(realpath "${1:?Pass the scratch directory}")
mode=${2:?Use test, forced, probe or compare}
engine=${CONTAINER_ENGINE:-podman}
export PGHOST=127.0.0.1 PGUSER=postgres PGPASSWORD=$(openssl rand -hex 20)
pg=$("$engine" run --rm -d -p 127.0.0.1::5432 -e POSTGRES_PASSWORD="$PGPASSWORD" docker.io/library/postgres:18-alpine)
pids=()
cleanup() {
    for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
    wait || true
    "$engine" stop "$pg" >/dev/null
}
trap cleanup EXIT
export PGPORT=$("$engine" port "$pg" 5432/tcp | cut -d: -f2)
for _ in {1..60}; do pg_isready -q -d postgres && break; sleep 1; done
export TEST_DATABASE_ADMIN_URL="postgres://postgres:$PGPASSWORD@127.0.0.1:$PGPORT/postgres"
unset JIT_FORCE_RLS
if [[ $mode != compare ]]; then
    cd "$work/core"
    filter=()
    case $mode in
        probe) filter=(--filter 'FullyQualifiedName~CatalogProbeTests|FullyQualifiedName~DatabaseTests|FullyQualifiedName~ProductsAreSearchedAndLookedUp|FullyQualifiedName~TheGeneralDiscountIsApportionedAndLimited|FullyQualifiedName~BalancePageAndTotalIncludeOnlyDescendantsOfTheRequestedCategory') ;;
        forced) export JIT_FORCE_RLS=1 ;;
        test) filter=(--filter 'FullyQualifiedName!~BothPoliciesRequireBothKeysEvenWithoutApplicationFilters&FullyQualifiedName!~ApplicationRoleRequiresBothKeysEvenWhenTheQueryOmitsFilters&FullyQualifiedName!~UnfilteredViewsRequireMatchingTenantAndCompany&FullyQualifiedName!~UnfilteredProductReadsAndUpdatesRequireBothKeys') ;;
        *) exit 2 ;;
    esac
    dotnet test tests/Decisao.Core.Api.Tests -c Release --no-build "${filter[@]}"
    exit
fi
export MAIL_MOCK=true STORAGE_BACKEND=memory JOBS_ENABLED=false EXTERNAL_LOOKUPS_ENABLED=false
export JWT_PRIVATE_KEY_LOCATION="$work/key.pem" JWT_PUBLIC_KEY_LOCATION="$work/pub.pem"
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$JWT_PRIVATE_KEY_LOCATION" 2>/dev/null
openssl pkey -in "$JWT_PRIVATE_KEY_LOCATION" -pubout -out "$JWT_PUBLIC_KEY_LOCATION"
ports=()
for db in native prototype; do
    createdb "$db"
    psql -Xq -d "$db" -v ON_ERROR_STOP=1 -f core/docker/local-access.sql
    export PORT=$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1])')
    export DATABASE_URL="postgres://core_app:core_local@127.0.0.1:$PGPORT/$db"
    export CORE_MIGRATIONS_CONNECTION="Host=127.0.0.1;Port=$PGPORT;Database=$db;Username=postgres;Password=$PGPASSWORD"
    bin="$work/out/Decisao.Core.Api"
    if [[ $db == native ]]; then bin=$(realpath "${3:?Path to native reference}"); fi
    (cd "$(dirname "$bin")"; exec "$bin") >"$work/$db.log" 2>&1 &
    pids+=("$!")
    ports+=("$PORT")
    for _ in {1..100}; do
        kill -0 "${pids[-1]}"
        curl -fs "http://127.0.0.1:$PORT/health/ready" >/dev/null && break
        sleep .3
    done
    curl -fs "http://127.0.0.1:$PORT/health/ready" >/dev/null
done
python3 -B bench/jit/measure.py "${ports[0]}" "${ports[1]}" >"$work/results.jsonl"
for db in native prototype; do
    psql -XqAt -v ON_ERROR_STOP=1 -d "$db" -f bench/ef/verify-core.sql >"$work/$db.totals"
    psql -XqAt -v ON_ERROR_STOP=1 -d "$db" -c 'select entity_name,action,count(*) from audit_logs group by 1,2 order by 1,2; select entity_type,rev_type,count(*) from audit_record group by 1,2 order by 1,2' >>"$work/$db.totals"
done
diff -u "$work"/{native,prototype}.totals
ps -o pid,rss,comm -p "${pids[0]},${pids[1]}"

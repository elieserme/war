#!/usr/bin/env bash
set -euo pipefail
umask 077
cd "$(dirname "$0")/../../.."
work=$(realpath "${1:?scratch}")
mode=${2:?tests, reads or profile}
tmp=$(mktemp -d)
export PGHOST=127.0.0.1 PGUSER=postgres
PGPASSWORD=$(openssl rand -hex 20)
export PGPASSWORD
pg=$(podman run -d --rm -p 127.0.0.1::5432 -e POSTGRES_PASSWORD="$PGPASSWORD" docker.io/library/postgres:18-alpine -c shared_preload_libraries=pg_stat_statements -c pg_stat_statements.track_planning=on)
cleanup() {
    podman stop "$pg" >/dev/null
    rm -f "$tmp"/{key,pub}
    rmdir "$tmp"
}
trap cleanup EXIT
PGPORT=$(podman port "$pg" 5432/tcp | cut -d: -f2)
export PGPORT
for _ in {1..60}; do pg_isready -q -d postgres && break; sleep 1; done
unset JIT_NO_POOL JIT_FORCE_RLS TRIAL_SHARED
if [[ $mode == tests ]]; then
    export TEST_DATABASE_ADMIN_URL="postgres://postgres:$PGPASSWORD@127.0.0.1:$PGPORT/postgres"
    for variant in dapper direct shared; do
        dir=$variant
        if [[ $variant == shared ]]; then dir=direct; export TRIAL_SHARED=1; fi
        export JIT_FORCE_RLS=1
        (cd "$work/$dir/core"
         python3 -B tests/test_client_routes.py
         dotnet test tests/Decisao.Core.Api.Tests -c Release --no-build --filter 'FullyQualifiedName~Product|FullyQualifiedName~Auth|FullyQualifiedName~Membership|FullyQualifiedName~Scope|FullyQualifiedName~CrudJson|FullyQualifiedName~CatalogProbe|FullyQualifiedName~DatabaseTests')
    done
    exit
fi
[[ $mode == reads || $mode == profile ]]
export PHASE="$mode"
export MAIL_MOCK=true STORAGE_BACKEND=memory JOBS_ENABLED=false EXTERNAL_LOOKUPS_ENABLED=false
export JWT_PRIVATE_KEY_LOCATION=$tmp/key JWT_PUBLIC_KEY_LOCATION=$tmp/pub
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$tmp/key" 2>/dev/null
openssl pkey -in "$tmp/key" -pubout -out "$tmp/pub"
psql -X -v ON_ERROR_STOP=1 -d postgres -c 'CREATE EXTENSION pg_stat_statements'
python3 -Bu bench/jit/choices/measure_choices.py "$work" "${3:?native}" "${4:?pooled EF}" "${5:?load2}"

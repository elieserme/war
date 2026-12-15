#!/usr/bin/env bash
# dotnet ef (the local tool of dotnet-tools.json) with the SDK of mise: ./ef.sh migrations add Name
set -euo pipefail
cd "$(dirname "$0")"
export DATABASE_URL="${DATABASE_URL:-postgres://decisao:decisao@localhost:5432/decisao}"
mise exec -- dotnet tool restore >/dev/null
exec mise exec -- dotnet ef --project src/Decisao.Api "$@"

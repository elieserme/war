#!/usr/bin/env bash
# dotnet ef with the SDK of mise: ./ef.sh migrations add Name
set -euo pipefail
cd "$(dirname "$0")/src/Decisao.Api"
export DOTNET_ROOT="$(mise where dotnet)"
export PATH="$DOTNET_ROOT:$HOME/.dotnet/tools:$PATH"
export DATABASE_URL="${DATABASE_URL:-postgres://decisao:decisao@localhost:5432/decisao}"
exec dotnet-ef "$@"

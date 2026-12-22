#!/usr/bin/env bash
# Run from a workstation with Docker, Bash, OpenSSL and .NET 11.
set -euo pipefail
cd "$(dirname "$0")"
dotnet tool restore
dotnet restore Decisao.slnx
dotnet build Decisao.slnx --no-restore -c Release -p:MobileFiscalContracts="${MOBILE_FISCAL_CONTRACTS:-false}" -p:ClientContracts="${CLIENT_CONTRACTS:-false}"
# Compare the built EF model with its snapshot before starting the disposable database.
dotnet ef migrations has-pending-model-changes --project src/Decisao.Infrastructure --configuration Release --no-build

# Use a fresh PostgreSQL cluster so isolation and migration checks cannot touch application data.
export POSTGRES_PASSWORD="$(openssl rand -hex 24)"
container=$(docker run --rm -d -p 127.0.0.1::5432 -e POSTGRES_PASSWORD postgres:18)
trap 'docker stop "$container" >/dev/null' EXIT
for attempt in {1..60}; do
    if docker exec "$container" pg_isready -h 127.0.0.1 -U postgres -q; then break; fi
    sleep 1
done
docker exec "$container" pg_isready -h 127.0.0.1 -U postgres
port=$(docker port "$container" 5432/tcp)
export DECISAO_TEST_ADMIN="Host=127.0.0.1;Port=${port##*:};Database=postgres;Username=postgres;Password=$POSTGRES_PASSWORD"
dotnet test tests/Decisao.Tests --no-build -c Release

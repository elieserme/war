#!/usr/bin/env bash
# The contract of the tests: the OpenAPI document of the Go API (api/), which this API follows.
# Run it after the Go API changes; OpenApiTests + Contract.cs then lists what this API still owes.
set -euo pipefail
cd "$(dirname "$0")"
out="$PWD/tests/Decisao.Core.Api.Tests/Contract/openapi.json"
(cd ../api && mise exec -- go run ./cmd/dev openapi "$out")
echo "wrote $out"

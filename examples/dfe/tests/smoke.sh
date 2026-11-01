#!/usr/bin/env bash
# End-to-end smoke tests for dfe-api (mock backend).
#
# Starts a throw-away server on a random port with a temporary database, then
# exercises the public HTTP contract. Requires bash, curl and python3.
#
# Usage: ./tests/smoke.sh [path-to-binary]
#   BIN=api/bin/dfeapi PORT=18080 ./tests/smoke.sh

set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
BIN="${1:-${BIN:-$ROOT/api/bin/dfeapi}}"
PORT="${PORT:-$((20000 + RANDOM % 10000))}"
API_KEY="${API_KEY:-smoke-key-$RANDOM}"
TMP_BASE="${TMPDIR:-/tmp/opencode}"
DATA_DIR="$(mktemp -d "$TMP_BASE/dfe-smoke.XXXXXX")"
LOG_FILE="$DATA_DIR/server.log"
BODY="$DATA_DIR/body"
HEADERS="$DATA_DIR/headers"
BASE="http://127.0.0.1:$PORT"
SERVER_PID=""

PASS=0
FAIL=0

cleanup() {
  if [[ -n "$SERVER_PID" ]] && kill -0 "$SERVER_PID" 2>/dev/null; then
    kill "$SERVER_PID" 2>/dev/null || true
    wait "$SERVER_PID" 2>/dev/null || true
  fi
  rm -rf "$DATA_DIR"
}
trap cleanup EXIT

if [[ ! -x "$BIN" ]]; then
  echo "binary not found: $BIN (run 'make build' first)" >&2
  exit 2
fi
command -v curl >/dev/null || { echo "curl is required" >&2; exit 2; }
command -v python3 >/dev/null || { echo "python3 is required" >&2; exit 2; }

pass() { PASS=$((PASS + 1)); printf '  ok   %s\n' "$1"; }
fail() { FAIL=$((FAIL + 1)); printf '  FAIL %s\n' "$1"; }

expect_status() {
  local name="$1" expected="$2" actual="$3"
  if [[ "$actual" == "$expected" ]]; then
    pass "$name (HTTP $actual)"
  else
    fail "$name (expected HTTP $expected, got $actual)"
    sed -n '1,5p' "$BODY" | sed 's/^/         /'
  fi
}

expect_contains() {
  local name="$1" needle="$2" file="$3"
  if grep -q -- "$needle" "$file"; then
    pass "$name"
  else
    fail "$name (missing '$needle')"
  fi
}

expect_header() {
  local name="$1" needle="$2" file="$3"
  if grep -qi -- "$needle" "$file"; then
    pass "$name"
  else
    fail "$name (missing header '$needle')"
  fi
}

# expect_json <name> <python expression over d> <file>
expect_json() {
  local name="$1" expr="$2" file="$3"
  if python3 - "$file" "$expr" <<'PY'
import json
import sys

with open(sys.argv[1], encoding="utf-8") as handle:
    d = json.load(handle)
sys.exit(0 if eval(sys.argv[2], {"d": d}) else 1)
PY
  then
    pass "$name"
  else
    fail "$name (json assertion: $expr)"
    sed -n '1,5p' "$file" | sed 's/^/         /'
  fi
}

request() {
  local method="$1" path="$2"
  shift 2
  curl -sS -m 10 -o "$BODY" -D "$HEADERS" -w '%{http_code}' \
    -X "$method" "$BASE$path" -H "X-Api-Key: $API_KEY" "$@"
}

echo "dfe-api smoke tests"
echo "  binary : $BIN"
echo "  port   : $PORT"
echo "  data   : $DATA_DIR"
echo

DFE_API_KEYS="$API_KEY" \
DFE_PORT="$PORT" \
DFE_HOST=127.0.0.1 \
DFE_DATA_DIR="$DATA_DIR" \
DFE_LOG_LEVEL=warn \
  "$BIN" >"$LOG_FILE" 2>&1 &
SERVER_PID=$!

READY=0
for _ in $(seq 1 50); do
  if curl -fsS -m 2 "$BASE/health" >/dev/null 2>&1; then
    READY=1
    break
  fi
  if ! kill -0 "$SERVER_PID" 2>/dev/null; then
    break
  fi
  sleep 0.2
done
if [[ "$READY" != "1" ]]; then
  echo "server did not become ready; log follows:" >&2
  cat "$LOG_FILE" >&2 || true
  exit 2
fi

NFe_KEY="35261011222333000181550010000000011000000010"
NFe_REJECT_KEY="35261011222333000181550010000000021000000026"
NFe_ERROR_KEY="35261011222333000181550010000000031000000031"

echo "health and auth"
code=$(curl -sS -m 10 -o "$BODY" -w '%{http_code}' "$BASE/health")
expect_status "health" 200 "$code"
expect_json "health payload" "d['status'] == 'ok'" "$BODY"

code=$(curl -sS -m 10 -o "$BODY" -w '%{http_code}' "$BASE/v1/nfe/status")
expect_status "status without key" 401 "$code"
expect_json "unauthorized error shape" "d['error']['code'] == 'unauthorized'" "$BODY"

code=$(request GET /v1/nfe/status)
expect_status "status with key" 200 "$code"

echo
echo "documentation"
code=$(curl -sS -m 10 -o "$BODY" -D "$HEADERS" -w '%{http_code}' "$BASE/docs")
expect_status "swagger ui page" 200 "$code"
expect_contains "swagger ui loads bundle" "/docs/swagger-ui-bundle.js" "$BODY"
expect_contains "swagger ui loads spec" "/openapi.yaml" "$BODY"

code=$(curl -sS -m 10 -o "$BODY" -D "$HEADERS" -w '%{http_code}' "$BASE/docs/swagger-ui.css")
expect_status "swagger ui css" 200 "$code"
expect_header "swagger ui css type" "content-type: text/css" "$HEADERS"

code=$(curl -sS -m 10 -o "$BODY" -D "$HEADERS" -w '%{http_code}' "$BASE/docs/swagger-ui-bundle.js")
expect_status "swagger ui bundle" 200 "$code"
expect_header "swagger ui bundle type" "application/javascript" "$HEADERS"

code=$(curl -sS -m 10 -o "$BODY" -D "$HEADERS" -w '%{http_code}' "$BASE/docs/unknown.js")
expect_status "unknown docs asset" 404 "$code"
expect_json "unknown docs asset is json" "d['error']['code'] == 'not_found'" "$BODY"

code=$(curl -sS -m 10 -o "$BODY" -D "$HEADERS" -w '%{http_code}' "$BASE/openapi.yaml")
expect_status "openapi document" 200 "$code"
expect_contains "openapi has docs path" "/docs:" "$BODY"
expect_contains "openapi title" "title: dfe-api" "$BODY"

echo
echo "NF-e"
code=$(request POST /v1/nfe/sign \
  -H 'Content-Type: application/xml' \
  --data-binary "@$ROOT/examples/nfe.xml")
expect_status "sign unavailable in mock" 501 "$code"
expect_json "sign error code" "d['error']['code'] == 'not_implemented'" "$BODY"

code=$(request POST /v1/nfe \
  -H 'Content-Type: application/xml' \
  -H 'Idempotency-Key: smoke-nfe-1' \
  --data-binary "@$ROOT/examples/nfe.xml")
expect_status "issue" 201 "$code"
expect_json "issue authorized" \
  "d['status'] == 'authorized' and d['chave'] == '$NFe_KEY' and d['cstat'] == 100" "$BODY"

code=$(request GET "/v1/nfe/$NFe_KEY")
expect_status "get document" 200 "$code"
expect_json "document persisted" "d['numero'] == '000000001'" "$BODY"

code=$(request GET "/v1/nfe/$NFe_KEY/xml")
expect_status "get xml" 200 "$code"
expect_contains "xml is nfeProc" "nfeProc" "$BODY"

code=$(request GET "/v1/nfe/$NFe_KEY/events")
expect_status "get events" 200 "$code"
expect_contains "issue event recorded" '"type" : "issue"' "$BODY"

code=$(request POST /v1/nfe \
  -H 'Content-Type: application/xml' \
  -H 'Idempotency-Key: smoke-nfe-1' \
  --data-binary "@$ROOT/examples/nfe.xml")
expect_status "idempotent replay" 200 "$code"
expect_json "replay flagged" "d['replayed'] is True" "$BODY"
expect_header "replay header" 'Idempotent-Replay: true' "$HEADERS"

code=$(request POST /v1/nfe \
  -H 'Content-Type: application/xml' \
  -H 'Idempotency-Key: smoke-nfe-1' \
  --data-binary "@$ROOT/examples/nfe-reject.xml")
expect_status "idempotency conflict" 409 "$code"
expect_json "conflict code" "d['error']['code'] == 'idempotency_conflict'" "$BODY"

code=$(request POST "/v1/nfe/$NFe_KEY/cancel" \
  -H 'Content-Type: application/json' \
  -d '{"justificativa":"curta"}')
expect_status "cancel rejects short justification" 422 "$code"

code=$(request POST "/v1/nfe/$NFe_KEY/cancel" \
  -H 'Content-Type: application/json' \
  -d '{"justificativa":"Erro de digitacao no pedido"}')
expect_status "cancel" 200 "$code"
expect_json "cancel keeps identity" \
  "d['status'] == 'cancelled' and d['numero'] == '000000001' and d['cnpj'] == '11222333000181'" "$BODY"

code=$(request POST /v1/nfe \
  -H 'Content-Type: application/xml' \
  --data-binary "@$ROOT/examples/nfe-reject.xml")
expect_status "authority rejection" 422 "$code"
expect_json "rejection details" \
  "d['error']['code'] == 'document_rejected' and d['error']['details']['status'] == 'rejected'" "$BODY"

echo
echo "NFS-e"
code=$(request POST /v1/nfse \
  -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: smoke-nfse-1' \
  --data-binary "@$ROOT/examples/nfse.json")
expect_status "issue" 201 "$code"
expect_json "issue authorized" \
  "d['status'] == 'authorized' and d['numero'] == '1'" "$BODY"

code=$(request GET /v1/nfse/1)
expect_status "get document" 200 "$code"
expect_json "verification code present" "d['codigoVerificacao'] != ''" "$BODY"

code=$(request GET /v1/nfse/1/xml)
expect_status "get xml" 200 "$code"
expect_contains "xml is NFSe" "<NFSe" "$BODY"

code=$(request POST /v1/nfse/1/cancel \
  -H 'Content-Type: application/json' \
  -d '{"motivo":"Servico cancelado a pedido do cliente"}')
expect_status "cancel" 200 "$code"
expect_json "cancel flagged" "d['status'] == 'cancelled' and d['link'] != ''" "$BODY"

code=$(request POST /v1/nfse \
  -H 'Content-Type: application/json' \
  --data-binary '{"numero":"9"}')
expect_status "validation error" 400 "$code"
expect_json "validation code" "d['error']['code'] == 'bad_request'" "$BODY"

echo
echo "read model"
code=$(request GET /v1/documents)
expect_status "list documents" 200 "$code"
expect_json "two kinds listed" \
  "d['count'] == 3 and {x['kind'] for x in d['data']} == {'nfe', 'nfse'}" "$BODY"

code=$(request GET '/v1/documents?kind=nfse&status=cancelled')
expect_status "filter documents" 200 "$code"
expect_json "filtered result" "d['count'] == 1 and d['data'][0]['kind'] == 'nfse'" "$BODY"

code=$(request GET /v1/stats)
expect_status "stats" 200 "$code"
expect_json "stats totals" \
  "d['total'] == 3 and d['byKind']['nfe'] == 2 and d['byKind']['nfse'] == 1" "$BODY"

code=$(request GET /v1/does-not-exist)
expect_status "unknown route" 404 "$code"
expect_json "json 404" "d['error']['code'] == 'not_found'" "$BODY"

code=$(request DELETE /v1/nfe)
expect_status "method not allowed" 405 "$code"
expect_json "json 405" "d['error']['code'] == 'method_not_allowed'" "$BODY"

echo
echo "error handling and retry"
code=$(request POST /v1/nfe \
  -H 'Content-Type: application/xml' \
  -H 'Idempotency-Key: smoke-nfe-error' \
  --data-binary "@$ROOT/examples/nfe-error.xml")
expect_status "gateway failure" 502 "$code"
expect_json "upstream error code" "d['error']['code'] == 'upstream_error'" "$BODY"

code=$(request GET "/v1/nfe/$NFe_ERROR_KEY")
expect_status "error document stored" 200 "$code"
expect_json "document marked error" "d['status'] == 'error'" "$BODY"

code=$(request POST /v1/nfe \
  -H 'Content-Type: application/xml' \
  -H 'Idempotency-Key: smoke-nfe-error' \
  --data-binary "@$ROOT/examples/nfe-error.xml")
expect_status "retry fails the same way" 502 "$code"

code=$(request GET /v1/stats)
expect_status "stats after retry" 200 "$code"
expect_json "retry reused the document" \
  "d['total'] == 4 and d['nfe']['error'] == 1" "$BODY"

code=$(request GET "/v1/nfe/$NFe_ERROR_KEY/events")
expect_status "error events" 200 "$code"
expect_json "both attempts recorded" \
  "sum(1 for e in d if e['type'] == 'issue_error') == 2" "$BODY"

echo
if [[ "$FAIL" -gt 0 ]]; then
  echo "FAILED: $FAIL failure(s), $PASS passed"
  echo "server log:"
  cat "$LOG_FILE" || true
  exit 1
fi
echo "PASSED: $PASS checks"

#!/usr/bin/env bash
# Development fixture only. The source API and the in-memory authority stay online, with dispatch paused.
set -euo pipefail
umask 077
binary=$(realpath "${1:?Pass the published API executable}")
source_db=${2:?Pass the synthetic smoke database container ID}
store=${3:?Pass the store UUID}
backup=
mode=${6:-signed}
records=4
if [[ $# == 5 || $# == 6 ]]; then
    [[ $mode == signed || $mode == reserved || $mode == unreserved || $mode == preissuer ]]
    if [[ $mode == reserved ]]; then records=3; fi
    if [[ $mode == unreserved ]]; then records=2; fi
    backup=$(realpath "$4")
    central=$5
    [[ -s $backup && $central =~ ^[0-9a-f-]{36}$ ]]
else
    [[ $# == 3 ]]
fi
engine=${CONTAINER_ENGINE:-docker}
[[ $engine == docker || $engine == podman ]]
[[ $source_db =~ ^[0-9a-f]{64}$ && $store =~ ^[0-9a-f-]{36}$ ]]
[[ ${DOTNET_ENVIRONMENT:-} == Development && ${FISCAL_SIMULATOR:-} == true ]]
[[ ${FISCAL_WORKER_URL:-} =~ ^http://127\.0\.0\.1:[0-9]+$ && ${PORT:-} =~ ^[0-9]+$ ]]
[[ ${RESTORE_PORT:-18148} =~ ^[0-9]+$ && ${RESTORE_PORT:-18148} != "$PORT" ]]
[[ -x $binary && -f ${TLS_CERT_FILE:-} && -f ${TLS_KEY_FILE:-} ]]
IFS= read -r token
IFS= read -r recovered_key
[[ -n $token && -n $recovered_key ]]
unset FISCAL_A1_KEY FISCAL_A1_NEXT_KEY DATABASE_URL CORE_MIGRATIONS_CONNECTION
export JOBS_ENABLED=false MAIL_MOCK=true STORAGE_BACKEND=memory EXTERNAL_LOOKUPS_ENABLED=false
source_url="https://127.0.0.1:$PORT"
export PORT=${RESTORE_PORT:-18148}
target_url="https://127.0.0.1:$PORT"
access=$(realpath "$(dirname "$0")/../docker/local-access.sql")
cd "$(dirname "$binary")"
temp=$(mktemp -d)
cleanup() {
    if [[ -n ${api:-} ]]; then
        kill "$api" 2>/dev/null || true
        wait "$api" || true
    fi
    if [[ -n ${target:-} ]]; then "$engine" stop "$target" >/dev/null; fi
    rm -rf -- "$temp"
}
trap cleanup EXIT

fetch() {
    printf 'Authorization: Bearer %s\n' "$token" | curl --silent --show-error --fail --max-time 15 \
        --noproxy '*' --cacert "$TLS_CERT_FILE" -H @- "$1/v1/fiscal/establishments/$store$2"
}

# Retain only hashes and non-sensitive queue metadata. Never print the XML, token or protocol.
snapshot() {
    local url=$1 dir=$2 attempts=${3:-2} id digest state protocol status
    mkdir "$dir"
    fetch "$url" "" | jq -ceS '.series | sort_by(.id) | select(length >= 2)' > "$dir/series"
    fetch "$url" /simulation/documents | jq -ceS 'sort_by(.id) | select(length == 2)' > "$dir/documents"
    jq -e '([.[].seriesId] | unique | length) == 2 and all(.[]; .simulation and .number > 0)' "$dir/documents" >/dev/null
    for id in $(jq -r '.[].id' "$dir/documents"); do
        [[ $id =~ ^[0-9a-f-]{36}$ ]]
        digest=$(fetch "$url" "/simulation/documents/$id/xml" | sha256sum | cut -d' ' -f1)
        jq -e --arg id "$id" --arg digest "${digest^^}" 'any(.[]; .id == $id and .digest == $digest)' "$dir/documents" >/dev/null
        printf '%s\n' "$digest" > "$dir/$id.xml.sha256"
        state=$(fetch "$url" "/homologation/dispatches/$id" | jq -ceS --arg id "$id" 'select(.documentId == $id)')
        printf '%s' "$state" | sha256sum > "$dir/$id.queue"
        status=$(jq -er --argjson attempts "$attempts" 'select((.status == "lookup" and .attempts == 1 and .protocol == null)
            or (.status == "authorized" and .attempts == $attempts)) | .status' <<<"$state")
        printf '%s\n' "$status" >> "$dir/status"
        if [[ $status == authorized ]]; then
            protocol=$(jq -er '.protocol | select(length > 0)' <<<"$state")
            fetch "$url" "/homologation/dispatches/$id/receipt" |
                jq -ej --arg id "$id" --arg digest "${digest^^}" --rawfile protocol <(printf '%s' "$protocol") \
                    'select(.id == $id and .digest == $digest and .protocol == $protocol) | .signedXml' |
                sha256sum | cut -d' ' -f1 | cmp - "$dir/$id.xml.sha256"
            printf '%s' "$protocol" | sha256sum > "$dir/$id.protocol"
        fi
    done
}

snapshot "$source_url" "$temp/before"
if [[ -n $backup ]]; then
    [[ $(cat "$temp/before/status") == $'authorized\nauthorized' ]]
    [[ -f $temp/before/$central.protocol ]]
else
    [[ $(sort "$temp/before/status") == $'authorized\nlookup' ]]
fi
restore_password=$(openssl rand -hex 24)
target=$("$engine" run -d --rm -p 127.0.0.1::5432 -e POSTGRES_PASSWORD="$restore_password" docker.io/library/postgres:18)
port=$("$engine" port "$target" 5432/tcp | cut -d: -f2)
for _ in {1..60}; do
    "$engine" exec "$target" pg_isready -h 127.0.0.1 -U postgres >/dev/null && break
    sleep 1
done
"$engine" exec "$target" createdb -U postgres recovered
if [[ -n $backup ]]; then
    cat "$backup"
else
    "$engine" exec "$source_db" pg_dump -U postgres -Fc smoke
fi |
    "$engine" exec -i "$target" pg_restore -U postgres --no-owner --no-acl --single-transaction --exit-on-error -d recovered
"$engine" exec -i "$target" psql -Xq -v ON_ERROR_STOP=1 -U postgres -d recovered < "$access"
export CORE_MIGRATIONS_CONNECTION="Host=127.0.0.1;Port=$port;Username=postgres;Password=$restore_password;Database=recovered"
export DATABASE_URL="postgres://core_app:core_local@127.0.0.1:$port/recovered"
SYNC_GENERATION=$(openssl rand -hex 16)
export SYNC_GENERATION
[[ -n $SYNC_GENERATION ]]

command_result() {
    "$binary" "$1" "$store" <<<"$token" >"$temp/result" 2>"$temp/error"
}
export FISCAL_A1_KEY="$recovered_key"
if [[ $mode != preissuer ]]; then
    if FISCAL_A1_KEY=$(openssl rand -base64 32) command_result check-fiscal-key; then
        echo 'Unexpected success with a different key.' >&2
        exit 1
    fi
    grep -qx fiscal_key_check_failed "$temp/error"
    if ! command_result check-fiscal-key || ! grep -qx "records=$records" "$temp/result"; then
        echo 'Recovered key or inventory mismatch. Dispatch remains paused.' >&2
        exit 1
    fi
    echo 'Restored key verified against all envelopes. Wrong key rejected.'
fi
"$binary" >"$temp/api.log" 2>&1 &
api=$!
for _ in {1..40}; do
    kill -0 "$api"
    curl -fs --noproxy '*' --cacert "$TLS_CERT_FILE" "$target_url/health/ready" >/dev/null && break
    sleep 1
done
kill -0 "$api"
# Only the isolated target receives writes. Keep test credentials and JSON out of argv.
target_request() {
    local status
    status=$(printf 'Authorization: Bearer %s\n' "$token" |
        curl -sS --max-time 15 --noproxy '*' --cacert "$TLS_CERT_FILE" -H @- -X "$1" \
            -H 'Content-Type: application/json' --data-binary @<(printf '%s' "$4") \
            -o "$temp/reply" -w '%{http_code}' "$endpoint$2")
    [[ $status == "$3" ]]
}

if [[ $mode == unreserved || $mode == preissuer ]]; then
    IFS= read -r request
    endpoint="$target_url/v1/fiscal/establishments/$store"
    document=$(jq -ce --arg id "$central" '.[] | select(.id == $id)' "$temp/before/documents")
    jq -e --argjson doc "$document" '.id == $doc.id and .saleId == $doc.saleId and .seriesId == $doc.seriesId' \
        <<<"$request" >/dev/null
    series_id=$(jq -er '.seriesId' <<<"$document")
    if [[ $mode == preissuer ]]; then
        status=$(printf 'Authorization: Bearer %s\n' "$token" |
            curl -sS --max-time 15 --noproxy '*' --cacert "$TLS_CERT_FILE" -H @- \
                -o /dev/null -w '%{http_code}' "$endpoint")
        [[ $status == 404 ]]
        sale=$(jq -er '.saleId' <<<"$document")
        printf 'Authorization: Bearer %s\n' "$token" |
            curl -fsS --max-time 15 --noproxy '*' --cacert "$TLS_CERT_FILE" -H @- \
                "$target_url/v1/sales-orders/$sale" | jq -e --arg sale "$sale" '.id == $sale' >/dev/null
        issuer=$(fetch "$source_url" "" | jq -ce '.issuer | del(.storeId) | .revision = 0')
        target_request PUT "" 200 "$issuer"
        jq -e '.revision == 1' "$temp/reply" >/dev/null
        command_result check-fiscal-key
        grep -qx records=0 "$temp/result"
        series=$(jq -ce --arg id "$series_id" '.[] | select(.id == $id and .terminalId == null)
            | {environment, model, series}' "$temp/before/series")
        target_request POST /series 201 "$series"
        series_id=$(jq -er 'select(.lastNumber == 0) | .id' "$temp/reply")
        [[ $series_id != "$(jq -r '.seriesId' <<<"$document")" ]]
        request=$(jq -ce --arg id "$series_id" '.seriesId = $id' <<<"$request")
        echo 'Issuer and series recreated in the copy. Sale found. No protected records to validate.'
    fi
    fetch "$target_url" "" | jq -ceS '.series | sort_by(.id)' >"$temp/series"
    jq -e --argjson doc "$document" --arg id "$series_id" 'any(.[]; .id == $id and .series == $doc.series
        and .lastNumber < $doc.number)' "$temp/series" >/dev/null
    fetch "$target_url" /simulation/documents | jq -ceS 'sort_by(.id)' >"$temp/documents"
    jq -e --argjson doc "$document" 'all(.[]; .id != $doc.id and .saleId != $doc.saleId)' "$temp/documents" >/dev/null
    for round in 1 2; do
        target_request POST /simulation/documents 409 "$request"
        jq -e '.code == "numbering_review_required"' "$temp/reply" >/dev/null
    done
    fetch "$target_url" "" | jq -ceS '.series | sort_by(.id)' | cmp - "$temp/series"
    fetch "$target_url" /simulation/documents | jq -ceS 'sort_by(.id)' | cmp - "$temp/documents"
    snapshot "$source_url" "$temp/source"
    diff -qr "$temp/before" "$temp/source"
    echo 'Later sale document and consumed number identified. Reservation refused twice. Source unchanged.'
    exit 0
fi
if [[ $mode == reserved ]]; then
    endpoint="$target_url/v1/fiscal/establishments/$store"
    event='{"id":"019b0151-055b-753b-9566-caa163deee50","action":"sign"}'
    for round in 1 2; do
        "$binary" check-nfce-reservation "$store" "$central" <<<"$token" >"$temp/result" 2>"$temp/error"
        grep -qx authorized_missing_xml "$temp/result"
        status=$(printf 'Authorization: Bearer %s\n' "$token" |
            curl -sS --max-time 15 --noproxy '*' --cacert "$TLS_CERT_FILE" -H @- \
                -H 'Content-Type: application/json' -d "$event" -o "$temp/refusal" -w '%{http_code}' \
                "$endpoint/simulation/documents/$central/events")
        [[ $status == 409 ]]
        jq -e '.code == "reservation_review_required"' "$temp/refusal" >/dev/null
    done
    for path in "simulation/documents/$central/xml" "homologation/dispatches/$central"; do
        status=$(printf 'Authorization: Bearer %s\n' "$token" |
            curl -sS --max-time 15 --noproxy '*' --cacert "$TLS_CERT_FILE" -H @- \
                -o /dev/null -w '%{http_code}' "$endpoint/$path")
        [[ $status == 404 ]]
    done
    fetch "$target_url" "" | jq -ceS '.series | sort_by(.id)' | cmp - "$temp/before/series"
    fetch "$target_url" /simulation/documents |
        jq -e --arg id "$central" --slurpfile original "$temp/before/documents" '
            def identity: {id, saleId, seriesId, series, number};
            any(.[]; .id == $id and .status == "requested" and .digest == null and .protocol == null
                and identity == ($original[0][] | select(.id == $id) | identity))' >/dev/null
    snapshot "$source_url" "$temp/source"
    diff -qr "$temp/before" "$temp/source"
    echo 'Prior authorization identified. Number preserved without a new signature or dispatch.'
    exit 0
fi
attempts=2
if [[ -n $backup ]]; then
    # Only the offline note was queued in the backup. Replay the central enqueue twice.
    attempts=1
    endpoint="$target_url/v1/fiscal/establishments/$store/homologation/dispatches/$central"
    for expected in 202 200; do
        status=$(printf 'Authorization: Bearer %s\n' "$token" |
            curl -sS --max-time 15 --noproxy '*' --cacert "$TLS_CERT_FILE" -H @- -X POST \
                -o "$temp/queued" -w '%{http_code}' "$endpoint")
        [[ $status == "$expected" ]]
        jq -e --arg id "$central" 'select(.documentId == $id and .status == "pending" and .attempts == 0)' \
            "$temp/queued" >/dev/null
    done
    command_result simulate-nfce
    grep -qx authorized "$temp/result"
else
    snapshot "$target_url" "$temp/restored"
    diff -qr "$temp/before" "$temp/restored"
    echo 'Series, documents, XML, protocol and queue match before resuming.'
fi
command_result simulate-nfce
grep -qx authorized "$temp/result"
command_result simulate-nfce
grep -qx idle "$temp/result"
snapshot "$target_url" "$temp/after" "$attempts"
[[ $(cat "$temp/after/status") == $'authorized\nauthorized' ]]
for item in "$temp/before"/{series,documents,*.xml.sha256,*.protocol}; do
    cmp "$item" "$temp/after/${item##*/}"
done
if [[ -z $backup ]]; then
    for item in "$temp/before"/*.protocol; do
        id=$(basename "$item" .protocol)
        cmp "$temp/before/$id.queue" "$temp/after/$id.queue"
    done
fi
snapshot "$source_url" "$temp/source"
diff -qr "$temp/before" "$temp/source"
echo 'Recovered lookup completed. Both receipts match the original XML. Source unchanged.'

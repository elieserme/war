#!/usr/bin/env bash
set -euo pipefail
umask 077
engine=${CONTAINER_ENGINE:-docker}
[[ $engine == docker || $engine == podman ]]

binary=$(realpath "${1:?Pass the path to the published Decisao.Core.Api executable}")
first_binary=$(realpath "${2:-$binary}")
cd "$(dirname "$0")/.."
temp=$(mktemp -d)
cleanup() {
    if [[ -n ${api:-} ]]; then
        kill "$api" 2>/dev/null || true
        wait "$api" || true
    fi
    if [[ -n ${db:-} ]]; then "$engine" stop "$db" >/dev/null; fi
    rm -rf -- "$temp"
}
trap cleanup EXIT

db=$("$engine" run --rm -d -p 127.0.0.1::5432 -e POSTGRES_PASSWORD=localtest docker.io/library/postgres:18-alpine)
port=$("$engine" port "$db" 5432/tcp | cut -d: -f2)
for _ in {1..60}; do
    "$engine" exec "$db" pg_isready -h 127.0.0.1 -U postgres >/dev/null && break
    sleep 1
done
"$engine" exec "$db" createdb -U postgres smoke
export CORE_MIGRATIONS_CONNECTION="Host=127.0.0.1;Port=$port;Username=postgres;Password=localtest;Database=smoke"
"$engine" exec -i "$db" psql -v ON_ERROR_STOP=1 -U postgres -d smoke <docker/local-access.sql

export DATABASE_URL="postgres://core_app:core_local@127.0.0.1:$port/smoke"
export JWT_PRIVATE_KEY_LOCATION="$temp/private.pem" JWT_PUBLIC_KEY_LOCATION="$temp/public.pem"
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$JWT_PRIVATE_KEY_LOCATION" 2>/dev/null
openssl pkey -in "$JWT_PRIVATE_KEY_LOCATION" -pubout -out "$JWT_PUBLIC_KEY_LOCATION"
unset QUESTPDF_LICENSE
export DOTNET_ENVIRONMENT=Production
export STORAGE_BACKEND=memory JOBS_ENABLED=false MAIL_MOCK=true EXTERNAL_LOOKUPS_ENABLED=false PORT=18138
base="http://127.0.0.1:$PORT"
for script in src/Decisao.Core.Api/Migrations/*.sql; do
    basename "$script"
done | LC_ALL=C sort >"$temp/expected"
start_api() {
    (cd "$(dirname "$1")" && exec "$1") &
    api=$!
    for _ in {1..60}; do
        kill -0 "$api"
        curl -fs "$base/health/ready" >/dev/null && break
        sleep 1
    done
    kill -0 "$api"
    curl -fsS "$base/health/ready" | jq -e '.status == "UP"'
}
start_api "$first_binary"
curl -fsS "$base/openapi/v1.json" | jq -e '.paths["/v1/platform/auth/recover"].post != null'
curl -fsS "$base/v1/auth/signup" --json '{
  "user":{"name":"Smoke","email":"native@example.test","password":"LocalSmoke2026!","acceptTerms":true},
  "company":{"cnpj":"11222333000181","legalName":"Smoke LTDA","tradeName":"Smoke"}
}' | jq -er 'select((.stores | length) == 1) | .accessToken | select(type == "string" and length > 0) | "Authorization: Bearer " + .' > "$temp/auth"
kill "$api"
wait "$api"
api=
start_api "$binary"
"$engine" exec "$db" psql -XAt -v ON_ERROR_STOP=1 -U postgres -d smoke \
    -c 'select scriptname from dbup.schema_versions order by schemaversionsid' >"$temp/applied"
diff -u "$temp/expected" "$temp/applied"
curl -fsS -H "@$temp/auth" "$base/v1/auth/me" >/dev/null
curl -fsS -H "@$temp/auth" "$base/v1/users" | jq -e 'select(length == 1) | .[0] | select(.isOwner and (.roles | length > 0))' > "$temp/owner"
member=$(jq -er '.id' "$temp/owner")
curl -fsS -H "@$temp/auth" "$base/v1/users/$member" | jq -e --slurpfile owner "$temp/owner" '. == $owner[0]'
# Only opt in after the upgraded binary is ready and the migration is journaled.
"$engine" exec "$db" psql -XAt -v ON_ERROR_STOP=1 -U postgres -d smoke \
    -c 'alter table public.product enable row level security, force row level security' \
    -c 'alter table public.unit enable row level security, force row level security' \
    -c 'alter table public.product_category enable row level security, force row level security' \
    -c 'alter table public.brand enable row level security, force row level security' \
    -c 'alter table public.brand_model enable row level security, force row level security' \
    -c 'alter table public.color enable row level security, force row level security' \
    -c 'alter table public.cost_center enable row level security, force row level security' \
    -c 'alter table public.contract_template enable row level security, force row level security' \
    -c 'alter table public.service_order_question enable row level security, force row level security'
unit=$(curl -fsS -H "@$temp/auth" "$base/v1/units?code=UN" | jq -er '.[0].id')
custom=$(curl -fsS -H "@$temp/auth" "$base/v1/units" --json '{"code":"Z9","description":"Sample"}' | jq -er '.id')
root=$(curl -fsS -H "@$temp/auth" "$base/v1/product-categories" --json '{"name":"Parts"}' | jq -er '.id')
child=$(curl -fsS -H "@$temp/auth" "$base/v1/product-categories" --json "$(jq -nc --arg id "$root" '{name:"Filters",parentId:$id}')" | jq -er '.id')
curl -fsS -H "@$temp/auth" "$base/v1/product-categories/tree" | jq -e --arg child "$child" '.[0].children[0].data.id == $child'
product=$(jq -nc --arg u "$unit" --arg c "$child" '{name:"Filter",sku:"P1",unitId:$u,categoryId:$c,salePrice:"10"}')
product_id=$(curl -fsS -H "@$temp/auth" "$base/v1/products" --json "$product" | jq -er 'select(.sku == "P1") | .id')
curl -fsS -H "@$temp/auth" "$base/v1/products/lookup?code=p1" | jq -e --arg id "$product_id" '.id == $id'
curl -fsS -H "@$temp/auth" "$base/v1/products/$product_id" | jq -e '.sku == "P1"'
curl -fsS -H "@$temp/auth" "$base/v1/products?categoryId=$root&q=Filter&size=1" | jq -e '.[0].sku == "P1"'
brand=$(curl -fsS -H "@$temp/auth" "$base/v1/brands" --json '{"name":"Sample","models":[{"name":"Pro"},{"name":"Lite"}]}' |
    jq -er 'select([.models[].name] == ["PRO","LITE"]) | .id')
curl -fsS -H "@$temp/auth" "$base/v1/brands?size=1" |
    jq -e --arg id "$brand" '.[0].id == $id and [.[0].models[].name] == ["PRO","LITE"]'
center=$(curl -fsS -H "@$temp/auth" "$base/v1/cost-centers" --json '{"name":"Admin"}' | jq -er '.id')
question=$(curl -fsS -H "@$temp/auth" "$base/v1/service-order-questions" --json '{"question":"Liga?","answerType":"yes_no","required":true}' | jq -er '.id')
curl -fsS -H "@$temp/auth" "$base/v1/cost-centers/$center" | jq -e '.name == "Admin"'
curl -fsS -H "@$temp/auth" "$base/v1/service-order-questions/$question" | jq -e '.question == "Liga?"'
color=$(curl -fsS -H "@$temp/auth" "$base/v1/colors" --json '{"name":"Pilot"}' | jq -er '.id')
curl -fsS -H "@$temp/auth" "$base/v1/colors/$color" | jq -e '.name == "PILOT"'
curl -fsS -H "@$temp/auth" "$base/v1/colors?size=1" | jq -e '.[0].name == "PILOT"'
curl -fsS -H "@$temp/auth" "$base/v1/colors/count" | jq -e '. == 1'
curl -fsS -H "@$temp/auth" "$base/v1/colors/export?format=json" | jq -e '.[0].name == "PILOT"'
store=$(curl -fsS -H "@$temp/auth" "$base/v1/stores" | jq -er '.[0].id')
customer=$(curl -fsS -H "@$temp/auth" "$base/v1/partners" --json '{"personType":"individual","name":"Print Test"}' | jq -er '.id')
ticket=$(jq -nc --arg question "$question" --arg store "$store" --arg customer "$customer" \
    '{storeId:$store, customerId:$customer, reportedIssue:"Test", answers:[{questionId:$question, answer:"sim"}], equipments:[{equipmentType:"Test"}], items:[]}')
order=$(curl -fsS -H "@$temp/auth" "$base/v1/service-orders" --json "$ticket" | jq -er '.id')
curl -fsS -H "@$temp/auth" "$base/v1/service-orders/$order/print" |
    jq -e '.company.document == "11222333000181" and .store.name != null and .customer.name == "Print Test" and (.contract.body | contains("Print Test"))'
template=$(curl -fsS -H "@$temp/auth" "$base/v1/contract-templates" \
    --json '{"kind":"service_order","name":"Local","body":"Order for {{cliente.nome}}"}' | jq -er '.id')
curl -fsS -H "@$temp/auth" "$base/v1/service-orders/$order/print" |
    jq -e '.contract.name == "Local" and .contract.body == "Order for Print Test"'
account=$(curl -fsS -H "@$temp/auth" "$base/v1/financial-accounts" | jq -er '.[] | select(.kind == "checking") | .id')
category=$(curl -fsS -H "@$temp/auth" "$base/v1/financial-categories?code=1.01" | jq -er '.[0].id')
entry=$(jq -nc --arg account "$account" --arg category "$category" \
    '{accountId:$account, categoryId:$category, direction:"credit", amount:"12.34", description:"Smoke"}')
day=$(curl -fsS -H "@$temp/auth" "$base/v1/financial-transactions" --json "$entry" | jq -er '.transactionDate')
curl -fsS -H "@$temp/auth" "$base/v1/financial-accounts/$account/statement?dateFrom=$day&dateTo=$day" |
    jq -e '.openingBalance == "0.00" and .closingBalance == "12.34" and (.transactions | length) == 1'
curl -fsS -H "@$temp/auth" "$base/v1/reports/dre?dateFrom=$day&dateTo=$day" |
    jq -e '.rows[0].amount == "12.34" and .rows[-1].amount == "12.34"'
curl -fsS -H "@$temp/auth" "$base/v1/reports/price-list?format=pdf" -o "$temp/report.pdf"
test "$(head -c 5 "$temp/report.pdf")" = '%PDF-'

title=$(jq -nc --arg center "$center" --arg category "$category" \
    '{kind:"receivable",costCenterId:$center,description:"Smoke",categoryId:$category,totalAmount:"10",installments:[{amount:"10",dueDate:"2025-01-01"}]}')
part=$(curl -fsS -H "@$temp/auth" "$base/v1/financial-titles" --json "$title" | jq -er '.installments[0].id')
installments="$base/v1/financial-installments"
curl -fsS -H "@$temp/auth" "$installments?status=open" | jq -e --arg id "$part" 'any(.[]; .id == $id and .remaining == "10.00")'
payment=$(jq -nc --arg account "$account" '{accountId:$account, amount:"4", expectedRemaining:"10"}')
curl -fsS -H "@$temp/auth" "$installments/$part/settle" --json "$payment" | jq -e '.remaining == "6.00" and .status == "partial"'
transactions="$base/v1/financial-transactions"
settlement=$(curl -fsS -H "@$temp/auth" "$transactions?kind=settlement" | jq -er --arg id "$part" '.[] | select(.installmentId == $id) | .id')
curl -fsS -H "@$temp/auth" "$transactions/$settlement/reverse" --json '{}' | jq -e '.amount == "4.00" and .kind == "reversal"'
curl -fsS -H "@$temp/auth" "$installments/$part" | jq -e '.remaining == "10.00" and .status == "open" and .paidAt == null'

"$engine" exec "$db" psql -v ON_ERROR_STOP=1 -U postgres -d smoke -c 'update plan set max_stores = 2 where is_default'
curl -fsS -H "@$temp/auth" "$base/v1/companies" --json '{
  "cnpj":"99888777000100","legalName":"Smoke II LTDA","tradeName":"Smoke II"
}' | jq -e '.tenantId == "99888777000100"'
curl -fsS -H "@$temp/auth" "$base/v1/auth/me" | jq -e '.company.id == "11222333000181" and (.companies | length) == 2'
# The changes feed holds recent writes back for five seconds.
for _ in {1..15}; do
    curl -fsS -H "@$temp/auth" "$base/v1/sync/changes?limit=1000" >"$temp/changes"
    if jq -e --arg id "$question" --arg brand "$brand" 'any(.changes[]; .entity == "service_order_question" and .id == $id) and any(.changes[]; .id == $brand)'  "$temp/changes" >/dev/null; then
        break
    fi
    sleep 1
done
jq -e --arg id "$question" 'any(.changes[]; .id == $id and .data.question == "Liga?")' "$temp/changes"
jq -e --arg id "$brand" 'any(.changes[]; .id == $id and [.data.models[].name] == ["PRO","LITE"])' "$temp/changes"
jq -e --arg id "$custom" 'any(.changes[]; .entity == "unit" and .id == $id and .data.code == "Z9")' "$temp/changes"
jq -e --arg id "$product_id" 'any(.changes[]; .entity == "product" and .id == $id and .data.sku == "P1")' "$temp/changes"
jq -e --arg id "$child" 'any(.changes[]; .entity == "category" and .id == $id and .data.name == "Filters")' "$temp/changes"
curl -fsS -H "@$temp/auth" "$base/v1/auth/switch-tenant" --json '{"tenantId":"99888777000100"}' |
  jq -er 'select(.company.id == "99888777000100" and (.stores | length) == 1) | "Authorization: Bearer " + .accessToken' > "$temp/second"
curl -fsS -H "@$temp/second" "$base/v1/billing/subscription" | jq -e '.usage.stores == 2 and .usage.users == 1'
test "$(curl -sS -o /dev/null -w '%{http_code}' -H "@$temp/second" "$base/v1/users/$member")" = 404
store=$(curl -fsS -H "@$temp/second" "$base/v1/stores" | jq -er 'select(length == 1) | .[0].id')
curl -fsS -H "@$temp/second" "$base/v1/auth/me" | jq -e --arg store "$store" '.stores == [$store]'
curl -fsS -H "@$temp/second" "$base/v1/units?code=UN" | jq -e --arg unit "$unit" 'length == 1 and .[0].id != $unit'
for resource in "products/$product_id" "products/lookup?code=p1" "units/$custom" "product-categories/$child" "brands/$brand" "contract-templates/$template" "cost-centers/$center" "service-order-questions/$question"; do
    test "$(curl -sS -o /dev/null -w '%{http_code}' -H "@$temp/second" "$base/v1/$resource")" = 404
done
curl -fsS -H "@$temp/second" "$base/v1/colors/count" | jq -e '. == 0'
test "$(curl -sS -o /dev/null -w '%{http_code}' -H "@$temp/second" "$base/v1/colors/$color")" = 404

curl -fsS -H "@$temp/second" "$base/v1/sync/changes?limit=1000" | jq -e --arg id "$question" --arg brand "$brand" --arg product "$product_id" 'all(.changes[]; .id != $id and .id != $brand and .id != $product)'

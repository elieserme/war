#!/usr/bin/env bash
# Smoke test do binário (sem SEFAZ/prefeitura/banco: o que depende deles só é conferido
# até a fila). Gera certificados de teste: TLS do servidor, cliente do "AOP" e um
# A1 autoassinado da empresa.
#
#   ./scripts/build.sh && ./tests/smoke.sh          (DFE_BIN e SCHEMAS para trocar)
set -uo pipefail
cd "$(dirname "$0")/.."
BIN="${DFE_BIN:-$PWD/build/dfe}"
SCHEMAS="${SCHEMAS:-/opt/acbr/Schemas}"
FIX="$PWD/tests/fixtures"
W="$(mktemp -d)"
HTTP=18180; HTTPS=18543
B="http://127.0.0.1:$HTTP"
FAIL=0
trap 'kill $PID 2>/dev/null; wait $PID 2>/dev/null; [ $FAIL -eq 0 ] && rm -rf "$W" || echo "arquivos em $W"' EXIT

ok()   { echo "ok   $1"; }
bad()  { echo "FALHA $1: $2"; FAIL=1; }
# check <nome> <status esperado> <trecho esperado no corpo> curl-args...
check() {
  local name="$1" want="$2" grep_="$3"; shift 3
  local out code
  out=$(curl -s -w '\n%{http_code}' "$@" | tr -d '\000'); code="${out##*$'\n'}"; out="${out%$'\n'*}"
  if [ "$code" != "$want" ]; then bad "$name" "HTTP $code (esperado $want): ${out:0:300}"; return; fi
  if [ -n "$grep_" ] && ! grep -q -- "$grep_" <<<"$out"; then bad "$name" "corpo sem '$grep_': ${out:0:300}"; return; fi
  ok "$name"
}

cd "$W"
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj "/CN=ca" -keyout ca.key -out ca.crt 2>/dev/null
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj "/CN=localhost" -keyout srv.key -out srv.crt 2>/dev/null
openssl req -newkey rsa:2048 -nodes -subj "/CN=origin-pull.cloudflare.net" -keyout cli.key -out cli.csr 2>/dev/null
openssl x509 -req -in cli.csr -CA ca.crt -CAkey ca.key -CAcreateserial -days 2 -out cli.crt 2>/dev/null
openssl req -x509 -newkey rsa:2048 -nodes -days 30 -subj "/CN=EMPRESA TESTE LTDA:11222333000181" -keyout a1.key -out a1.crt 2>/dev/null
openssl pkcs12 -export -inkey a1.key -in a1.crt -out a1.pfx -passout pass:1234
mkdir data

DFE_DATA_DIR="$W/data" DFE_SECRET_KEY=smoke-0123456789abcdef0123456789abcdef \
DFE_HTTP_PORT=$HTTP DFE_HTTP_BIND=127.0.0.1 DFE_HTTPS_PORT=$HTTPS DFE_HTTPS_BIND=127.0.0.1 \
DFE_TLS_CERT=srv.crt DFE_TLS_KEY=srv.key DFE_AOP=true DFE_AOP_CA=ca.crt \
DFE_CLIENT_ID=smoke DFE_CLIENT_SECRET=smoke-secret-0123456789abcdef DFE_SCHEMAS_DIR="$SCHEMAS" \
DFE_SYNC_WAIT_MS=3000 DFE_WS_TIMEOUT_MS=3000 \
  "$BIN" serve > serve.log 2>&1 &
PID=$!
for _ in $(seq 40); do curl -s -o /dev/null "$B/health" && break; sleep 0.25; done

if ! curl -s -o /dev/null "$B/health"; then FAIL=1; echo "servidor não subiu:"; tail -5 serve.log; exit 1; fi
check "health" 200 '' "$B/health"
# AOP: sem certificado de cliente o TLS é recusado
if curl -sk -o /dev/null "https://127.0.0.1:$HTTPS/health"; then bad "aop sem certificado" "conexão aceita"; else ok "aop sem certificado recusado"; fi
check "aop com certificado" 200 '' -k --cert cli.crt --key cli.key "https://127.0.0.1:$HTTPS/health"

TOK=$(curl -s "$B/oauth/token" -d grant_type=client_credentials -d client_id=smoke -d client_secret=smoke-secret-0123456789abcdef \
  -d scope="empresa nfe nfse boleto" | python3 -c 'import json,sys;print(json.load(sys.stdin)["access_token"])')
[ -n "$TOK" ] && ok "token" || bad "token" "sem access_token"
H="Authorization: Bearer $TOK"
J="Content-Type: application/json"
check "sem token" 401 '"error"' "$B/empresas"
check "token errado" 401 '' -H "Authorization: Bearer x" "$B/empresas"

check "empresa inexistente" 404 '' -X PUT -H "$H" -H "$J" -d '{}' "$B/empresas/11222333000181"
EMP='{"cpf_cnpj":"11222333000181","nome_razao_social":"EMPRESA TESTE LTDA","inscricao_estadual":"","inscricao_municipal":"12345678","email":"a@b.c","endereco":{"logradouro":"Rua A","numero":"1","bairro":"Centro","codigo_municipio":"3106200","cidade":"Belo Horizonte","uf":"mg","cep":"30130-000"}}'
check "criar empresa" 200 '"uf":"MG"' -X POST -H "$H" -H "$J" -d "$EMP" "$B/empresas"
check "empresa duplicada" 409 '' -X POST -H "$H" -H "$J" -d "$EMP" "$B/empresas"
check "validação empresa" 400 'validacao' -X POST -H "$H" -H "$J" -d '{"cpf_cnpj":"123"}' "$B/empresas"
PFX=$(base64 -w0 a1.pfx)
check "certificado" 200 '11222333000181' -X PUT -H "$H" -H "$J" -d "{\"certificado\":\"$PFX\",\"password\":\"1234\"}" "$B/empresas/11222333000181/certificado"
check "certificado senha errada" 400 '' -X PUT -H "$H" -H "$J" -d "{\"certificado\":\"$PFX\",\"password\":\"x\"}" "$B/empresas/11222333000181/certificado"
check "config nfe" 200 '"CRT":1' -X PUT -H "$H" -H "$J" -d '{"CRT":1,"ambiente":"homologacao"}' "$B/empresas/11222333000181/nfe"
check "config nfse sem senha na saída" 200 'numeracao_automatica' -X PUT -H "$H" -H "$J" \
  -d '{"regTrib":{"opSimpNac":1,"regEspTrib":0},"prefeitura":{"login":"u","senha":"segredo"},"numeracao_automatica":true,"ambiente":"homologacao"}' \
  "$B/empresas/11222333000181/nfse"
if curl -s -H "$H" "$B/empresas/11222333000181/nfse" | grep -q segredo; then bad "senha da prefeitura" "exposta"; else ok "senha da prefeitura oculta"; fi

# NF-e: emitente de MG (cUF 31)
python3 - "$FIX/nfe.json" > nfe.json <<'PY'
import json,sys
d=json.load(open(sys.argv[1]))
i=d["infNFe"]; i["ide"]["cUF"]=31; i["ide"]["cMunFG"]="3106200"
json.dump(d,sys.stdout)
PY
check "nfe prévia xml" 200 '<emit><CNPJ>11222333000181' -X POST -H "$H" -H "$J" -d @nfe.json "$B/nfe/previa/xml"
curl -s -X POST -H "$H" -H "$J" -d @nfe.json "$B/nfe/previa/pdf" -o previa.pdf
head -c 4 previa.pdf | grep -q '%PDF' && ok "nfe prévia pdf" || bad "nfe prévia pdf" "não é PDF"
check "nfe emitir (fila)" 200 '"status":"' -X POST -H "$H" -H "$J" -d @nfe.json "$B/nfe"

check "nfse cidades" 200 '"@count"' -H "$H" "$B/nfse/cidades"
check "nfse cidade nacional" 200 'PadraoNacional' -H "$H" "$B/nfse/cidades/3106200"
check "nfse cidade inexistente" 404 '' -H "$H" "$B/nfse/cidades/9999999"
R=$(curl -s -X POST -H "$H" -H "$J" -d @"$FIX/dps.json" "$B/nfse/dps")
ID=$(python3 -c 'import json,sys;print(json.loads(sys.argv[1])["id"])' "$R" 2>/dev/null)
[ -n "$ID" ] && ok "nfse dps (${R:0:0}$(python3 -c 'import json,sys;d=json.loads(sys.argv[1]);print(d["status"],d["DPS"])' "$R"))" || bad "nfse dps" "$R"
curl -s -H "$H" "$B/nfse/$ID/xml/dps" > dps.xml
if [ -f "$SCHEMAS/NFSe/PadraoNacional/1.01/DPS_v1.01.xsd" ] && command -v xmllint >/dev/null; then
  (cd "$SCHEMAS/NFSe/PadraoNacional/1.01" && xmllint --noout --schema DPS_v1.01.xsd "$W/dps.xml" 2>/dev/null) \
    && ok "dps válida no XSD" || bad "dps no XSD" "$(cd "$SCHEMAS/NFSe/PadraoNacional/1.01" && xmllint --noout --schema DPS_v1.01.xsd "$W/dps.xml" 2>&1 | head -2)"
fi
check "nfse referência repetida" 200 "$ID" -X POST -H "$H" -H "$J" -d @"$FIX/dps.json" "$B/nfse/dps"
check "nfse cancelar não autorizada" 400 '' -X POST -H "$H" -H "$J" -d '{"codigo":"1","motivo":"x"}' "$B/nfse/$ID/cancelamento"
check "nfse listar" 200 "$ID" -H "$H" "$B/nfse?cpf_cnpj=11222333000181"

# boletos (sem banco: o registro fica na fila; confere contas, cálculo, PDF e regras)
check "boleto bancos" 200 '"numero":"001"' -H "$H" "$B/boletos/bancos"
check "boleto conta incompleta" 400 'validacao' -X POST -H "$H" -H "$J" -d '{"banco":"banco_do_brasil"}' \
  "$B/empresas/11222333000181/contas-cobranca"
CONTA=$(curl -s -X POST -H "$H" -H "$J" "$B/empresas/11222333000181/contas-cobranca" -d '{
  "nome":"BB","banco":"banco_do_brasil","ambiente":"homologacao","agencia":"1234","agencia_digito":"5",
  "conta":"12345","conta_digito":"6","convenio":"3128557","carteira":"17","modalidade":"35",
  "codigo_beneficiario":"3128557","credenciais":{"client_id":"cid","client_secret":"segredo-smoke","key_user":"app-key"},
  "titulo_padrao":{"multa":{"tipo":"percentual","valor":2}},"nosso_numero":{"proximo":100}}')
CID=$(python3 -c 'import json,sys;print(json.loads(sys.argv[1]).get("id",""))' "$CONTA")
[ -n "$CID" ] && ok "boleto conta" || bad "boleto conta" "${CONTA:0:300}"
if grep -q 'segredo-smoke' <<<"$CONTA"; then bad "boleto conta esconde segredo" "client_secret na resposta"; else ok "boleto conta esconde segredo"; fi
check "boleto contas listar" 200 "$CID" -H "$H" "$B/empresas/11222333000181/contas-cobranca"
sed "s/CONTA_ID/$CID/" "$FIX/boleto.json" > boleto.json
check "boleto prévia pdf" 200 '%PDF' -X POST -H "$H" -H "$J" -d @boleto.json "$B/boletos/previa/pdf"
check "boleto validação" 400 'pagador' -X POST -H "$H" -H "$J" -d "{\"conta_id\":\"$CID\",\"titulo\":{\"valor\":1,\"vencimento\":\"2030-01-01\"}}" "$B/boletos"
BOL=$(curl -s -X POST -H "$H" -H "$J" -d @boleto.json "$B/boletos")
BID=$(python3 -c 'import json,sys;print(json.loads(sys.argv[1]).get("id",""))' "$BOL")
if grep -q '"nosso_numero":"100"' <<<"$BOL" && grep -q '"linha_digitavel":"00190.00009 03128.557000 00000.100' <<<"$BOL"; then
  ok "boleto criar (nosso número e linha digitável)"; else bad "boleto criar" "${BOL:0:300}"; fi
check "boleto referência repetida" 200 "$BID" -X POST -H "$H" -H "$J" -d @boleto.json "$B/boletos"
check "boleto nosso número duplicado" 409 'nosso_numero_duplicado' -X POST -H "$H" -H "$J" \
  -d "$(sed 's/smoke-boleto-1/smoke-boleto-2/; s/"valor": 150.5,/"valor": 150.5, "nosso_numero": "100",/' boleto.json)" "$B/boletos"
check "boleto pdf" 200 '%PDF' -H "$H" "$B/boletos/$BID/pdf"
check "boleto comandos" 200 '"tipo":"registro"' -H "$H" "$B/boletos/$BID/comandos"
check "boleto alteração inválida" 400 'comando' -X POST -H "$H" -H "$J" -d '{"comando":"xyz"}' "$B/boletos/$BID/alteracao"
check "boleto listar" 200 "$BID" -H "$H" "$B/boletos?cpf_cnpj=11222333000181"
check "boleto proximo já usado" 400 'nosso_numero.proximo' -X PUT -H "$H" -H "$J" "$B/empresas/11222333000181/contas-cobranca/$CID" -d '{
  "banco":"banco_do_brasil","ambiente":"homologacao","agencia":"1234","agencia_digito":"5","conta":"12345","conta_digito":"6",
  "convenio":"3128557","carteira":"17","modalidade":"35","codigo_beneficiario":"3128557","nosso_numero":{"proximo":100}}'
TOK2=$(curl -s "$B/oauth/token" -d grant_type=client_credentials -d client_id=smoke -d client_secret=smoke-secret-0123456789abcdef \
  -d scope="nfe" | python3 -c 'import json,sys;print(json.load(sys.stdin)["access_token"])')
check "boleto sem escopo" 403 '' -H "Authorization: Bearer $TOK2" "$B/boletos/bancos"

# documentação: OpenAPI de todas as rotas servidas e a página do Scalar, sem token
check "openapi" 200 '"/boletos"' "$B/openapi/v1.json"
curl -s "$B/openapi/v1.json" > openapi.json
OUT=$(python3 - openapi.json <<'PY'
import json, re, sys
d = json.load(open(sys.argv[1], encoding='utf-8'))
ops = [(m, p, o) for p, it in d['paths'].items() for m, o in it.items() if m in ('get', 'post', 'put', 'delete', 'patch')]
sem = ['%s %s' % (m.upper(), p) for m, p, o in ops if o.get('x-dfe-sem-documentacao')]
txt = json.dumps(d)
refs = sorted({'%s/%s' % r for r in re.findall(r'"#/components/(\w+)/([^"]+)"', txt) if r[1] not in d['components'].get(r[0], {})})
ids = [o['operationId'] for _, _, o in ops if 'operationId' in o]
dup = sorted({i for i in ids if ids.count(i) > 1})
print('ok' if not (sem or refs or dup) else 'sem documentação: %s; refs quebradas: %s; operationId repetido: %s' % (sem, refs, dup))
PY
)
[ "$OUT" = ok ] && ok "openapi completo (rotas, refs, operationId)" || bad "openapi completo" "$OUT"
check "docs (scalar)" 200 '/openapi/v1.json' "$B/docs"
# o Scalar vem do próprio dfe (embutido), em gzip para quem aceita e puro para quem não
JS=$(curl -s "$B/docs" | grep -o '/docs/scalar-[0-9.]*\.js' | head -1)
if [ -z "$JS" ] || curl -s "$B/docs" | grep -q 'https\?://'; then
  bad "docs sem CDN" "script: '${JS:-nenhum}'"
else
  curl -s -D gz.h -o scalar.gz -H 'Accept-Encoding: gzip' "$B$JS"
  curl -s -D plain.h -o scalar.js "$B$JS"
  if grep -qi '^content-encoding: gzip' gz.h && ! grep -qi '^content-encoding' plain.h \
     && grep -qi '^content-type: text/javascript' plain.h \
     && gunzip -c scalar.gz | cmp -s - scalar.js && [ "$(stat -c %s scalar.js)" -gt 1000000 ]; then
    ok "docs: scalar embutido ($JS)"
  else
    bad "docs: scalar embutido" "$JS: $(head -c 300 gz.h plain.h)"
  fi
fi
# as fontes que o Scalar pede também vêm do dfe
FONTS=$(grep -o '/docs/fonts/[a-z0-9.-]*' scalar.js | sort -u)
if grep -q 'fonts\.scalar\.com' scalar.js || [ -z "$FONTS" ]; then
  bad "docs: fontes embutidas" "o Scalar ainda aponta para fonts.scalar.com"
else
  MISS=""
  for f in $FONTS; do
    [ "$(curl -s -o /dev/null -w '%{http_code} %{content_type}' "$B$f")" = "200 font/woff2" ] || MISS="$MISS $f"
  done
  [ -z "$MISS" ] && ok "docs: fontes embutidas ($(echo "$FONTS" | wc -l))" || bad "docs: fontes embutidas" "faltam:$MISS"
fi
check "docs: licença das fontes" 200 'Open Font License' "$B/docs/fonts/inter-LICENSE.txt"
check "docs: fonte inexistente" 404 '' "$B/docs/fonts/nada.woff2"

echo
[ $FAIL -eq 0 ] && echo "smoke: tudo certo" || { echo "smoke: houve falhas (log: $W/serve.log)"; exit 1; }

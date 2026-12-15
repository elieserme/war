#!/usr/bin/env bash
# Baixa o Scalar (@scalar/api-reference) do registro npm, confere o sha512 publicado pelo
# npm e deixa o bundle do navegador comprimido em $SCALAR_DIR/scalar.js.gz, que o
# build.sh embute no binário (a página /docs não depende de CDN).
#
#   SCALAR_DIR pasta de saída, padrão ./build/scalar
#
# Para trocar de versão: SCALAR_VERSION e SCALAR_SHA512 aqui (o sha512 é o
# "dist.integrity" de https://registry.npmjs.org/@scalar/api-reference/<versão>, em
# hexadecimal) e ScalarVersion em src/DFe.Docs.pas.
set -euo pipefail
cd "$(dirname "$0")/.."

SCALAR_VERSION=1.25.130
SCALAR_SHA512=9c06fc4e82bf96016f0e10ef0bff1caf20ed347a0e133688e0314d33a084f5eafde6dcbb8985260ea9e38bc050574c9377946cf61a7705c2661e6afa740c7931
SCALAR_DIR="${SCALAR_DIR:-build/scalar}"

OUT="$SCALAR_DIR/scalar.js.gz"
if [ -f "$OUT" ] && [ "$(cat "$SCALAR_DIR/VERSION" 2>/dev/null)" = "$SCALAR_VERSION" ]; then
  exit 0
fi

mkdir -p "$SCALAR_DIR"
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
curl -fsSL --retry 3 -o "$TMP/scalar.tgz" \
  "https://registry.npmjs.org/@scalar/api-reference/-/api-reference-$SCALAR_VERSION.tgz"
echo "$SCALAR_SHA512  $TMP/scalar.tgz" | sha512sum -c --quiet - \
  || { echo "fetch-scalar: sha512 não confere" >&2; exit 1; }
tar -xzf "$TMP/scalar.tgz" -C "$TMP" package/dist/browser/standalone.js
gzip -9 -n -c "$TMP/package/dist/browser/standalone.js" > "$OUT.tmp"
mv "$OUT.tmp" "$OUT"
echo "$SCALAR_VERSION" > "$SCALAR_DIR/VERSION"
echo "fetch-scalar: Scalar $SCALAR_VERSION em $OUT ($(stat -c %s "$OUT") bytes)"

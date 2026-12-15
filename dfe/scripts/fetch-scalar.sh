#!/usr/bin/env bash
# Baixa do registro npm o Scalar (@scalar/api-reference) e as fontes que ele usa (Inter e
# JetBrains Mono, dos pacotes @fontsource-variable), confere o sha512 publicado pelo npm
# de cada pacote e prepara em $SCALAR_DIR o que o build.sh embute no binário, para a
# página /docs não buscar nada fora do dfe:
#   scalar.js.gz  o bundle do navegador, com https://fonts.scalar.com/ trocado por
#                 /docs/fonts/, comprimido
#   fonts/        as 13 fontes com os nomes que o Scalar pede (inter-latin.woff2, ...)
#                 e as licenças (OFL-1.1)
#
#   SCALAR_DIR pasta de saída, padrão ./build/scalar
#
# Para trocar de versão: a versão e o sha512 aqui (o sha512 é o "dist.integrity" de
# https://registry.npmjs.org/<pacote>/<versão>, em hexadecimal).
set -euo pipefail
cd "$(dirname "$0")/.."

SCALAR_VERSION=1.25.130
SCALAR_SHA512=9c06fc4e82bf96016f0e10ef0bff1caf20ed347a0e133688e0314d33a084f5eafde6dcbb8985260ea9e38bc050574c9377946cf61a7705c2661e6afa740c7931
INTER_VERSION=5.3.2
INTER_SHA512=b8266f54c917487c7f6487f1e1a8551451f58b223e2e6daeb4f2395f5d8d5d77e80235819b9d2d0ba37d7259b9bc1ac0974166d2c6b956b9ebd6a606704b3aec
MONO_VERSION=5.3.1
MONO_SHA512=bcc4fa1992de9071924be5b19a221c22203bad2b6e7433ca54c35ecc35689d2ffc715075dafc85d1b846007596049b93ab873c5587f7ebf37e78c2e194fb1006
SCALAR_DIR="${SCALAR_DIR:-build/scalar}"

STAMP="$SCALAR_VERSION inter-$INTER_VERSION mono-$MONO_VERSION"
if [ -f "$SCALAR_DIR/scalar.js.gz" ] && [ "$(cat "$SCALAR_DIR/STAMP" 2>/dev/null)" = "$STAMP" ]; then
  exit 0
fi

TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT

# fetch <pacote> <versão> <sha512>: extrai em $TMP/<nome>/package
fetch() {
  local pkg="$1" ver="$2" sha="$3" name="${1##*/}"
  curl -fsSL --retry 3 -o "$TMP/$name.tgz" "https://registry.npmjs.org/$pkg/-/$name-$ver.tgz"
  echo "$sha  $TMP/$name.tgz" | sha512sum -c --quiet - \
    || { echo "fetch-scalar: sha512 de $pkg@$ver não confere" >&2; exit 1; }
  mkdir -p "$TMP/$name"
  tar -xzf "$TMP/$name.tgz" -C "$TMP/$name"
}
fetch @scalar/api-reference "$SCALAR_VERSION" "$SCALAR_SHA512"
fetch @fontsource-variable/inter "$INTER_VERSION" "$INTER_SHA512"
fetch @fontsource-variable/jetbrains-mono "$MONO_VERSION" "$MONO_SHA512"

rm -rf "$SCALAR_DIR"
mkdir -p "$SCALAR_DIR/fonts"

JS="$TMP/api-reference/package/dist/browser/standalone.js"
WANT=$(grep -o 'https://fonts\.scalar\.com/[a-z0-9.-]*' "$JS" | sed 's|.*/||' | sort -u)
for f in $WANT; do
  # inter-latin.woff2 -> @fontsource-variable/inter/files/inter-latin-wght-normal.woff2
  case "$f" in
    inter-*) src="$TMP/inter/package/files/${f%.woff2}-wght-normal.woff2" ;;
    mono-*)  src="$TMP/jetbrains-mono/package/files/jetbrains-${f%.woff2}-wght-normal.woff2" ;;
    *) src="" ;;
  esac
  [ -n "$src" ] && [ -f "$src" ] || { echo "fetch-scalar: sem fonte para $f" >&2; exit 1; }
  cp "$src" "$SCALAR_DIR/fonts/$f"
done
cp "$TMP/inter/package/LICENSE" "$SCALAR_DIR/fonts/inter-LICENSE.txt"
cp "$TMP/jetbrains-mono/package/LICENSE" "$SCALAR_DIR/fonts/mono-LICENSE.txt"

sed 's|https://fonts\.scalar\.com/|/docs/fonts/|g' "$JS" > "$TMP/standalone.js"
if grep -q 'fonts\.scalar\.com' "$TMP/standalone.js"; then
  echo "fetch-scalar: sobrou fonts.scalar.com no bundle" >&2; exit 1
fi
gzip -9 -n -c "$TMP/standalone.js" > "$SCALAR_DIR/scalar.js.gz"
echo "$SCALAR_VERSION" > "$SCALAR_DIR/VERSION"
echo "$STAMP" > "$SCALAR_DIR/STAMP"
echo "fetch-scalar: Scalar $SCALAR_VERSION ($(stat -c %s "$SCALAR_DIR/scalar.js.gz") bytes) e $(echo "$WANT" | wc -w) fontes em $SCALAR_DIR"

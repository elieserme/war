#!/usr/bin/env bash
# Compila o dfe com o Free Pascal e as fontes do ACBr (sem Lazarus IDE/LCL visual).
#
#   ACBR_DIR  pasta com o trunk2 do ACBr (Fontes/), padrão /opt/acbr
#   LAZ_DIR   pasta do Lazarus (LazUtils e LCL nogui), padrão /usr/lib/lazarus/3.0
#   BUILD_DIR saída, padrão ./build
set -euo pipefail
cd "$(dirname "$0")/.."

ACBR_DIR="${ACBR_DIR:-/opt/acbr}"
LAZ_DIR="${LAZ_DIR:-$(ls -d /usr/lib/lazarus/* 2>/dev/null | sort -V | tail -1)}"
BUILD_DIR="${BUILD_DIR:-build}"
MODE="${MODE:-release}"

[ -d "$ACBR_DIR/Fontes/ACBrComum" ] || { echo "ACBr não encontrado em $ACBR_DIR (rode scripts/fetch-acbr.sh)" >&2; exit 1; }
[ -f "$LAZ_DIR/components/lazutils/lazutf8.pas" ] || { echo "LazUtils não encontrado em $LAZ_DIR (apt install lazarus-src)" >&2; exit 1; }

mkdir -p "$BUILD_DIR/lib" "$BUILD_DIR/inc"
# docs/*.json embutidos no binário (DFe.Docs) como array de bytes
embed() {
  local src="$1" name="$2" out="$3" n
  n=$(stat -c %s "$src")
  {
    echo "const $name: array[0..$((n - 1))] of Byte = ("
    od -An -v -tu1 -w32 "$src" | sed -E 's/^ +//; s/ +/,/g; s/$/,/' | sed '$ s/,$//'
    echo ");"
  } > "$out.tmp"
  cmp -s "$out.tmp" "$out" 2>/dev/null && rm "$out.tmp" || mv "$out.tmp" "$out"
}
embed docs/acbr.json OpenAPIAcbr "$BUILD_DIR/inc/openapi_acbr.inc"
embed docs/dfe.json OpenAPIDfe "$BUILD_DIR/inc/openapi_dfe.inc"
# o Scalar da página /docs (baixado uma vez do npm, comprimido)
SCALAR_DIR="$BUILD_DIR/scalar" ./scripts/fetch-scalar.sh
embed "$BUILD_DIR/scalar/scalar.js.gz" ScalarJsGz "$BUILD_DIR/inc/scalar_js.inc"
echo "const ScalarVersion = '$(cat "$BUILD_DIR/scalar/VERSION")';" > "$BUILD_DIR/inc/scalar_version.inc.tmp"
cmp -s "$BUILD_DIR/inc/scalar_version.inc.tmp" "$BUILD_DIR/inc/scalar_version.inc" 2>/dev/null \
  && rm "$BUILD_DIR/inc/scalar_version.inc.tmp" \
  || mv "$BUILD_DIR/inc/scalar_version.inc.tmp" "$BUILD_DIR/inc/scalar_version.inc"
CFG="$BUILD_DIR/fpc.cfg"
{
  echo "-Mobjfpc"
  echo "-Sh"
  echo "-dNOGUI"
  echo "-dLCLnogui"
  echo "-dUseCThreads"
  if [ "$MODE" = "debug" ]; then echo "-g"; echo "-gl"; echo "-O0"; else echo "-O2"; echo "-Xs"; fi
  echo "-vew"
  echo "-Fusrc"
  echo "-Fi$BUILD_DIR/inc"
  for d in components/lazutils lcl lcl/widgetset lcl/interfaces/nogui components/freetype; do
    echo "-Fu$LAZ_DIR/$d"
  done
  echo "-Fi$LAZ_DIR/lcl/include"
  echo "-Fi$LAZ_DIR/components/lazutils"
  # Todas as pastas de fontes do ACBr, menos as de relatórios visuais (Fortes, FastReport,
  # LazReport), Delphi/VCL/FMX/Android e o NFS-e antigo (o NFSeX substitui).
  find -L "$ACBR_DIR/Fontes" -name '*.pas' -printf '%h\n' | sort -u \
    | grep -v -E '/(FR|Fortes|LazReport|Fast|Rave|QR|RL|Android|iOS|IntraWeb|VCL|FMX|Indy|Delphi)($|/)|ACBrDFe/ACBrNFSe($|/)|JediWin32|CodeGear|/Ole($|/)|TGif|ZLibExGZ|json4delphi|JsonDataObjects|Elgin|Gertec|TecToy' \
    | while read -r d; do echo "-Fu$d"; echo "-Fi$d"; done
} > "$CFG"

rm -f "$BUILD_DIR/dfe"
set +e
fpc @"$CFG" -FU"$BUILD_DIR/lib" -FE"$BUILD_DIR" src/dfe.lpr > "$BUILD_DIR/build.log" 2>&1
RC=$?
set -e
grep -v -E '^(Note|Hint)|: (Note|Hint):|Warning: (Symbol|Implicit string|Local variable|Unit ".*" is deprecated|Function result|Mixing signed|range check|Comparison might|Converting the operands|Type size mismatch|unreachable code|Constructing a class|Case statement)|^Compiling |inlined$' "$BUILD_DIR/build.log" | grep -E '^(DFe\.|dfe\.lpr)|Error|Fatal|Linking|lines compiled' || true
[ $RC -eq 0 ] && [ -x "$BUILD_DIR/dfe" ] && echo "OK: $BUILD_DIR/dfe"
exit $RC

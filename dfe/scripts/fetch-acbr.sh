#!/usr/bin/env bash
# Baixa do SVN do ACBr (trunk2) só as pastas que o dfe compila, mais os schemas
# de NF-e e NFS-e, numa revisão fixa: o build fica reproduzível.
#
#   ACBR_DIR  destino, padrão /opt/acbr
#   ACBR_REV  revisão do SVN, padrão a testada com este código
set -euo pipefail

ACBR_DIR="${ACBR_DIR:-/opt/acbr}"
ACBR_REV="${ACBR_REV:-49770}"
BASE="https://svn.code.sf.net/p/acbr/code/trunk2"

# O SourceForge derruba conexões longas com frequência: repete cada pasta
export_dir() {
  local src="$1" dst="$2" i
  for i in $(seq 1 10); do
    if svn export -q --force -r "$ACBR_REV" "$BASE/$src" "$dst"; then return 0; fi
    echo "falha ao baixar $src (tentativa $i), repetindo..." >&2
    rm -rf "$dst"
    sleep $((i * 3))
  done
  echo "não foi possível baixar $src" >&2
  return 1
}

mkdir -p "$ACBR_DIR/Fontes" "$ACBR_DIR/Schemas"
for d in ACBrComum ACBrDFe ACBrOpenSSL ACBrLibXML2 PCNComum Terceiros ACBrDiversos ACBrTCP ACBrBoleto ACBrSerial ACBrIntegrador ACBrPIXCD; do
  echo "Fontes/$d"
  export_dir "Fontes/$d" "$ACBR_DIR/Fontes/$d"
done
for d in NFe NFSe; do
  echo "Schemas/$d"
  export_dir "Exemplos/ACBrDFe/Schemas/$d" "$ACBR_DIR/Schemas/$d"
done
echo "$ACBR_REV" > "$ACBR_DIR/REVISION"
echo "ACBr r$ACBR_REV em $ACBR_DIR"

# Auditoria da baixa individual em 24/12/2026

Mantivemos a otimização. A baixa individual passou de 20 para 18 instruções SQL. As 2.080 revisões de atualização dos quatro bancos tiveram conteúdo equivalente por posição no ciclo e os saldos conferiram. A mediana pareada da baixa diminuiu nas quatro rodadas. Com o banco limitado a um núcleo, o p95 aumentou 8,7%. A cauda de latência ainda precisa de validação em host dedicado.

## Baixa individual

Os tempos estão em milissegundos. A coluna de leitura SQL inclui o título e suas parcelas. A última coluna conta os pares de blocos em que a versão nova teve menor mediana.

| Perfil | p50 anterior | p50 novo | p95 anterior | p95 novo | Leitura SQL anterior / nova | Variação pareada | Pares |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Sem cota | 15,887 | 14,424 | 26,138 | 25,413 | 1,219 / 0,650 | −8,91% | 17/24 |
| Um núcleo | 17,633 | 16,985 | 37,768 | 41,042 | 1,404 / 0,705 | −6,90% | 16/24 |

## Ciclo de baixa e estorno

Em 80 ciclos por versão, a mediana passou de 32,922 para 31,533 ms e o p95 de 41,593 para 39,811 ms. As alocações por ciclo caíram de 380.723 para 300.667 bytes, redução de 21,0%. A mediana da baixa isolada dentro do ciclo caiu de 15,231 para 13,498 ms. A do estorno variou de 15,777 para 15,916 ms.

## O que mudou

A [baixa individual](../../../core/src/Decisao.Core.Api/Features/Finance/SettlementPosting.cs) bloqueia a parcela e o título, valida o saldo e exige principal positivo. O valor pago da parcela necessariamente muda. O fluxo dispensa a leitura anterior do título e das parcelas e a construção do snapshot anterior. Após o recálculo, o Core lê o estado final e grava a revisão na mesma transação. Se o título não puder ser relido, a transação falha.

No [lote](../../../core/src/Decisao.Core.Api/Features/Finance/Settlements.cs), o Core preserva o estado inicial de cada título e compara com o estado final uma vez depois de processar todos os itens. Os [créditos de compras](../../../core/src/Decisao.Core.Api/Features/Finance/PurchaseCredits.cs) também mantêm a comparação. O estorno conserva seu fluxo. O [teste de histórico](../../../core/tests/Decisao.Core.Api.Tests/Features/FinanceOperationTests.cs) compara revisões e títulos completos, inclusive após repetição de operação anterior, conflito de saldo e pagamentos sucessivos. O teste do lote verifica rollback e revisão única por título.

## Método

O [cliente de baixa](settlement.mjs) repete o [experimento isolado](SETTLEMENT.md#método) com o Core híbrido anterior e a versão otimizada, sem o cabeçalho de tempos. Cada bloco liquida parcialmente as mesmas dez parcelas e estorna os dez lançamentos. Após cada rodada, o cliente compara o campo `data` de todas as revisões de atualização com o do bloco inicial na posição correspondente e confere o valor pago esperado. O identificador e o horário de cada revisão variam. Somando aquecimento e medição, são 520 atualizações por banco, 2.080 nos quatro bancos.

A comparação de baixa usa 960 requisições medidas, com 240 por versão em cada perfil. O p50 e o p95 são calculados sobre as requisições individuais. A variação pareada usa a mediana das razões entre as medianas de cada par de blocos. O tempo SQL de leitura do título e das parcelas inclui planejamento e execução no PostgreSQL, com a mediana das médias por bloco. A cota de um núcleo vale para o banco. O host é compartilhado e o cliente é sequencial.

O [ensaio complementar](README.md#método) mede 2.240 requisições em mais dois bancos sem cota. Ele combina consultas e ciclos de baixa e estorno e verifica a repetição entre versões. A medição de alocações usa o contador do processo em cópias temporárias Native AOT Linux x64. O contador inclui trabalho interno da API.

## Reprodução

Na raiz, use o utilitário `patch`, .NET 11 e os [pré-requisitos de publicação e medição](../../access/saturation/README.md#reprodução). A [diferença da versão anterior](before-audit.patch) restaura apenas o código de referência em uma cópia temporária. Os binários com contador de alocações são exclusivos para teste isolado.

```bash
set -euo pipefail
work=$(mktemp -d)
mkdir -p "$work/base/core"
cp core/{Directory.Build.props,global.json} "$work/base/core/"
tar -C core --exclude=bin --exclude=obj --exclude='.env*' --exclude='*.pem' --exclude='*.pfx' -cf - src | tar -xf - -C "$work/base/core"
patch --batch --fuzz=0 -p0 -d "$work/base/core" < bench/mapper/finance/before-audit.patch
patch --batch --fuzz=0 -p0 -d "$work/base/core" < bench/audit/revision/previous.patch
build=$PWD/bench/mapper/print/build.sh
(cd "$work/base" && bash "$build" "$work/before")
mkdir -p "$work/optimized/core"
cp core/{Directory.Build.props,global.json} "$work/optimized/core/"
tar -C core --exclude=bin --exclude=obj --exclude='.env*' --exclude='*.pem' --exclude='*.pfx' -cf - src | tar -xf - -C "$work/optimized/core"
patch --batch --fuzz=0 -p0 -d "$work/optimized/core" < bench/audit/revision/previous.patch
(cd "$work/optimized" && bash "$build" "$work/after")
runner=bench/access/saturation/run.sh
before=$work/before/out/Decisao.Core.Api
after=$work/after/out/Decisao.Core.Api
for mode in limited shared; do
    for reverse in 0 1; do
        BENCH_CONTROL=settlement BENCH_AUDIT=1 BENCH_REVERSE=$reverse \
            bash "$runner" "$before" "$after" "$mode" > "$work/audit-$mode-$reverse.jsonl"
    done
done
for reverse in 0 1; do
    BENCH_CONTROL=finance BENCH_REVERSE=$reverse \
        bash "$runner" "$before" "$after" shared > "$work/audit-cycle-$reverse.jsonl"
done
python3 bench/mapper/finance/settlement.py --audit "$work"
python3 bench/mapper/finance/verify.py "$work/after" "$work"/audit-cycle-{0,1}.jsonl
```

Dados das rodadas com [um núcleo](audit-limited-0.jsonl) e [ordem invertida](audit-limited-1.jsonl), [sem cota](audit-shared-0.jsonl) e [ordem invertida](audit-shared-1.jsonl) e do ciclo [inicial](audit-cycle-0.jsonl) e [invertido](audit-cycle-1.jsonl).

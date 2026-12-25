# Tempo por etapa da baixa financeira em 24/12/2026

Nas 960 baixas medidas, o principal conjunto de custos foi a auditoria do título. Na versão híbrida, ela consumiu 26,22% do tempo HTTP acumulado com cota de um núcleo no PostgreSQL e 26,64% sem cota. O maior custo individual foi registrar o lançamento e atualizar o saldo da conta. A leitura da parcela com bloqueio e mapeamento Dapper.AOT ficou abaixo de 2,5% nos dois perfis.

A piora do p95 com cota observada no [ensaio anterior](SETTLEMENT.md) não se repetiu. A variação do host e a instrumentação impedem concluir que a latência de produção melhorou.

| Perfil | Versão | HTTP p50 (ms) | HTTP p95 (ms) | Auditoria p50 (ms) | Auditoria p95 (ms) |
| --- | --- | ---: | ---: | ---: | ---: |
| Um núcleo | Referência | 17,557 | 32,090 | 4,593 | 9,121 |
| Um núcleo | Híbrida | 15,900 | 28,335 | 4,150 | 8,258 |
| Sem cota | Referência | 16,714 | 30,068 | 4,231 | 8,606 |
| Sem cota | Híbrida | 16,940 | 29,928 | 4,437 | 8,176 |

## Distribuição do tempo na versão híbrida

A tabela mostra a participação no tempo HTTP acumulado. As colunas de requisições lentas usam as mesmas 12 requisições para todas as etapas de cada perfil.

| Etapa | Um núcleo | 5% mais lentas | Sem cota | 5% mais lentas |
| --- | ---: | ---: | ---: | ---: |
| Leitura do título antes | 6,57% | 6,84% | 6,58% | 8,09% |
| Leitura do título depois | 6,67% | 6,71% | 6,74% | 7,10% |
| Construção dos snapshots | 2,17% | 1,24% | 2,25% | 1,67% |
| Comparação e gravação da revisão | 10,82% | 10,74% | 11,07% | 10,60% |
| Lançamento e atualização da conta | 14,78% | 16,23% | 14,44% | 18,47% |
| Commit | 10,88% | 10,54% | 11,41% | 8,51% |
| Recálculo do título | 9,54% | 10,01% | 9,54% | 10,71% |
| Leitura da parcela com bloqueio | 2,35% | 2,62% | 2,43% | 2,24% |
| Demais etapas e tempo externo | 36,22% | 35,07% | 35,54% | 32,61% |

## Experimento posterior

A [comparação de auditoria](AUDIT.md) verificou o efeito de retirar a leitura anterior na baixa individual. Este perfil preserva a versão anterior por meio de um [patch](before-audit.patch) aplicado somente à cópia temporária. A reprodução requer o utilitário `patch`.

## Método

O [gerador](profile.py) cria duas cópias temporárias do Core. A referência usa os arquivos financeiros de `afdb8ea1`. A segunda usa a implementação híbrida. Somente as cópias recebem um cronômetro por requisição e um cabeçalho `Server-Timing`. A medição começa na entrada do endpoint e termina após o commit. Os executáveis de teste não devem ser implantados.

O [cliente](settlement.mjs) exige 20 etapas na ordem esperada em cada baixa. Confere a resposta por parcela, os lançamentos, a recomposição do saldo e 520 revisões de atualização por banco. Os dados registrados contêm durações e contagens. O [procedimento da baixa isolada](SETTLEMENT.md#método) mantém os estornos fora do intervalo medido. Usamos quatro bancos PostgreSQL 18 descartáveis, um por rodada. Cada perfil tem duas rodadas com ordem inicial invertida. Cada executável recebe 240 baixas medidas por perfil, mais 20 de aquecimento.

Os tempos incluem a espera assíncrona em cada etapa. A parcela externa corresponde ao tempo HTTP restante, incluindo middleware, transporte, montagem do cabeçalho e descompressão pelo cliente. Os percentuais usam a soma das durações da etapa dividida pela soma das durações HTTP do grupo. O grupo dos 5% mais lentos contém as 12 maiores durações HTTP de cada versão e perfil. A auditoria agrupa as duas leituras do título com suas 20 parcelas, a geração dos dois snapshots e a gravação da revisão. O tempo de SQL de `pg_stat_statements` já está contido nas etapas. A comparação inclui as mudanças de SQL e de mapeamento.

Os testes usam um cliente sequencial em host compartilhado. A cota de um núcleo aplica-se ao contêiner do banco. Cada perfil deve ser lido separadamente. A instrumentação acrescenta custo nas duas versões, e o teste não mede a capacidade de produção.

## Reprodução

A partir da raiz, instale os [pré-requisitos](../../access/saturation/README.md#reprodução) e as ferramentas de publicação Native AOT do .NET 11. Execute apenas em ambiente isolado.

```bash
set -e
work=$(mktemp -d)
for version in before after; do
    python3 bench/mapper/finance/profile.py "$work/$version" "$version"
done
for mode in limited shared; do
    for reverse in 0 1; do
        BENCH_CONTROL=settlement BENCH_STAGES=1 BENCH_REVERSE=$reverse \
            bash bench/access/saturation/run.sh "$work/before/out/Decisao.Core.Api" \
            "$work/after/out/Decisao.Core.Api" "$mode" > "$work/stages-$mode-$reverse.jsonl"
    done
done
python3 bench/mapper/finance/stages.py "$work"
```

O [verificador](stages.py) sem argumentos lê as rodadas [com cota 1](stages-limited-0.jsonl), [com cota 2](stages-limited-1.jsonl), [sem cota 1](stages-shared-0.jsonl) e [sem cota 2](stages-shared-1.jsonl).

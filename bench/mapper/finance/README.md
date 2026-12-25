# Parcelas, baixas e estornos no Core híbrido

Em 24/12/2026, mantivemos Dapper.AOT nas duas leituras com bloqueio e usamos Npgsql direto para apresentar parcelas. A API ficou com 34 linhas líquidas a menos que a referência original. Frente ao protótipo com cinco interceptores, as alocações caíram 15,6% no detalhe e 13,5% na lista. Frente ao original, ficaram até 1,1% maiores nos três cenários medidos.

A latência variou. Contra o original, a mediana do detalhe caiu 9,1%, mas o p95 subiu 16,1%. A mediana da baixa aumentou 12,2% contra o original e 14,4% contra o protótipo. O ciclo completo variou em direções diferentes nas duas comparações. A [investigação da baixa](SETTLEMENT.md) repetiu a medição em blocos separados dos estornos e registrou a variação entre instâncias idênticas.

Foram 4.480 requisições cronometradas, 2.240 por comparação. Cada versão tem 480 amostras por leitura e 80 ciclos de baixa e estorno em cada comparação. Os tempos estão em milissegundos. A última coluna conta os pares de blocos em que a versão híbrida teve mediana menor. Compare os números dentro de cada tabela, pois a carga do host variou entre rodadas.

## Comparação com o Core original

| Operação | p50 referência | p50 híbrido | p95 referência | p95 híbrido | Pares |
| --- | ---: | ---: | ---: | ---: | ---: |
| Detalhe | 3,078 | 2,798 | 5,667 | 6,580 | 12/16 |
| Lista de 20 parcelas | 3,166 | 3,223 | 6,233 | 6,246 | 8/16 |
| Baixa | 17,000 | 19,069 | 27,731 | 27,340 | 4/16 |
| Estorno | 19,444 | 18,957 | 28,394 | 26,388 | 9/16 |
| Ciclo completo | 38,019 | 37,206 | 51,212 | 55,372 | 10/16 |

| Alocações | Bytes referência | Bytes híbrido | Variação |
| --- | ---: | ---: | ---: |
| Detalhe | 13.391 | 13.504 | +0,8% |
| Lista de 20 parcelas | 34.130 | 34.376 | +0,7% |
| Ciclo completo | 376.494 | 380.772 | +1,1% |

## Comparação com o protótipo com cinco interceptores

| Operação | p50 referência | p50 híbrido | p95 referência | p95 híbrido | Pares |
| --- | ---: | ---: | ---: | ---: | ---: |
| Detalhe | 2,843 | 2,755 | 5,264 | 5,328 | 7/16 |
| Lista de 20 parcelas | 4,001 | 3,959 | 12,760 | 9,989 | 11/16 |
| Baixa | 16,168 | 18,496 | 29,766 | 31,322 | 5/16 |
| Estorno | 20,871 | 20,585 | 32,353 | 33,093 | 4/16 |
| Ciclo completo | 37,138 | 39,265 | 60,682 | 72,399 | 4/16 |

| Alocações | Bytes referência | Bytes híbrido | Variação |
| --- | ---: | ---: | ---: |
| Detalhe | 16.012 | 13.509 | -15,6% |
| Lista de 20 parcelas | 39.798 | 34.430 | -13,5% |
| Ciclo completo | 381.308 | 380.781 | -0,1% |

## Escopo e validação

- O [estorno](../../../core/src/Decisao.Core.Api/Features/Finance/ReverseTransaction.cs) consulta o lançamento ativo e a [baixa](../../../core/src/Decisao.Core.Api/Features/Finance/SettlementPosting.cs) consulta a parcela e o título com `FOR UPDATE`. Ambas usam a conexão e a transação de escrita existentes. O escopo vem do tenant e da empresa do usuário autenticado.
- O [detalhe da parcela](../../../core/src/Decisao.Core.Api/Features/Finance/Installments.cs) usa a mesma projeção tipada de 19 campos da lista e da [resposta da baixa](../../../core/src/Decisao.Core.Api/Features/Finance/Settlements.cs). O leitor Npgsql constrói a resposta diretamente nos três caminhos. O cálculo do saldo, a formatação e as datas ficam em um único método.
- O [teste de concorrência](../../../core/tests/Decisao.Core.Api.Tests/Features/FinanceOperationTests.cs) disputa o mesmo saldo com IDs de operação distintos. Verifica os conflitos, a igualdade das respostas da parcela, a recomposição do saldo e as revisões do título. O [teste nativo](../../../core/tests/native-smoke.sh) percorre lista, baixa, estorno e detalhe.

## Método

Cada comparação usa duas rodadas com bancos PostgreSQL 18 descartáveis e executáveis Native AOT Linux x64. A referência inclui a alteração de impressão e usa os cinco arquivos financeiros de `afdb8ea1`. A versão nova muda o mapeamento, usa os identificadores autenticados diretamente no SQL e reforça o escopo das junções. A comparação principal mede o conjunto das mudanças. A comparação adicional usa como referência o protótipo local com cinco interceptores. Nesse protótipo, o detalhe usava `QuerySingleOrDefaultAsync`, a lista e a baixa usavam `GetRowParser` e os três caminhos criavam um registro intermediário por parcela. Apenas a comparação principal pode ser reconstruída a partir do Git.

O [cliente](measure.mjs) alterna a ordem dos executáveis em oito pares de blocos e inverte a ordem inicial na segunda rodada. Cada bloco de leitura tem 30 requisições e cada bloco de escrita tem cinco ciclos de baixa e estorno, com três aquecimentos por cenário e versão em cada rodada. As leituras comparam os corpos byte a byte. O título tem 20 parcelas de 100,00. Cada baixa abate 30,00 e movimenta 33,00 após juros, multa e desconto. O estorno recompõe o saldo de 1.000,00 da conta.

O cliente consulta a outra versão para localizar o lançamento e repete a primeira baixa e o primeiro estorno de cada bloco nela após a reversão. As respostas repetidas devem coincidir com as originais. Essas consultas auxiliares ficam fora dos tempos HTTP medidos. Ao fim de cada rodada, o teste confere a lista original, o saldo, o valor pago e 172 revisões de atualização, incluindo aquecimento.

O p50 e o p95 usam todas as amostras individuais do cenário nas duas rodadas. O tempo do ciclo é a soma das durações de baixa e estorno daquela operação. As alocações são medianas das médias por bloco obtidas pelo contador do processo, descontado o custo de leitura. Os dados são locais, com um usuário e chamadas sequenciais. Não estimam capacidade em produção.

## Reprodução

Para reproduzir este ensaio histórico, use o utilitário `patch` e a [diferença da versão anterior](before-audit.patch) em uma cópia temporária. A [otimização da auditoria](AUDIT.md) tem uma comparação própria.

Siga os [pré-requisitos do teste de saturação](../../access/saturation/README.md#reprodução) com .NET 11 e as ferramentas de Native AOT. O [gerador](../print/build.sh) acrescenta uma rota para contar alocações somente em cópias de medição. Use esses binários em ambiente isolado. A partir da raiz, execute os comandos abaixo.

```bash
work=$(mktemp -d "$PWD/core/src/Decisao.Core.Api/bin/finance.XXXXXX")
mkdir -p "$work/base/core"
cp core/{Directory.Build.props,global.json} "$work/base/core/"
tar -C core --exclude=bin --exclude=obj --exclude='.env*' --exclude='*.pem' --exclude='*.pfx' -cf - src | tar -xf - -C "$work/base/core"
git archive afdb8ea1 core/src/Decisao.Core.Api/Features/Finance | tar -xf - -C "$work/base"
patch --batch --fuzz=0 -p0 -d "$work/base/core" < bench/audit/revision/previous.patch
build=$PWD/bench/mapper/print/build.sh
(cd "$work/base" && bash "$build" "$work/before")
mkdir -p "$work/hybrid/core"
cp core/{Directory.Build.props,global.json} "$work/hybrid/core/"
tar -C core --exclude=bin --exclude=obj --exclude='.env*' --exclude='*.pem' --exclude='*.pfx' -cf - src | tar -xf - -C "$work/hybrid/core"
patch --batch --fuzz=0 -p0 -d "$work/hybrid/core" < bench/mapper/finance/before-audit.patch
patch --batch --fuzz=0 -p0 -d "$work/hybrid/core" < bench/audit/revision/previous.patch
(cd "$work/hybrid" && bash "$build" "$work/after")
runner=bench/access/saturation/run.sh
before=$work/before/out/Decisao.Core.Api
after=$work/after/out/Decisao.Core.Api
BENCH_CONTROL=finance bash "$runner" "$before" "$after" shared > "$work/results.jsonl"
BENCH_CONTROL=finance BENCH_REVERSE=1 bash "$runner" "$before" "$after" shared > "$work/reverse.jsonl"
python3 bench/mapper/finance/verify.py "$work/after" "$work/results.jsonl" "$work/reverse.jsonl"
```

O [verificador](verify.py) confere os dois interceptores de baixa e estorno, o cancelamento da chave financeira e os dados da [primeira rodada](results.jsonl) e da [rodada invertida](reverse.jsonl).

Para conferir a comparação adicional com o protótipo, use a [rodada inicial](trial.jsonl) e a [invertida](trial-reverse.jsonl) com a publicação híbrida gerada acima.

```bash
python3 bench/mapper/finance/verify.py "$work/after" bench/mapper/finance/{trial,trial-reverse}.jsonl
```

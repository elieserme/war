# Desempenho por operação do catálogo em 24/12/2026

**Manter uma linha por vínculo e adiar a expansão da consulta combinada.** O detalhe de produto isolado consumiu menos CPU do banco nos quatro pares. A busca por SKU teve a menor vazão e o maior p95. Na carga mista, a ordem das versões coincidiu com o resultado de latência em todas as rodadas.

Validamos 444.046 respostas em 32 janelas, incluindo 141.796 listas, 115.405 buscas e 186.845 detalhes. Em cada janela, as proporções de proprietários, vendedores e usuários com três perfis ficaram a menos de 0,2 ponto percentual das metas de 25%, 50% e 25%. Os valores seguem a ordem **uma linha por perfil / uma linha por vínculo**.

| Carga | Req/s | Variação | Pares com maior vazão | p95 (ms) | p99 (ms) | CPU do banco (ms/req) |
|---|---:|---:|---:|---:|---:|---:|
| Lista | 1.577 / 1.728 | +9,6% | 3/4 | 8,25 / 7,51 | 10,35 / 9,24 | 1,337 / 1,242 |
| Busca | 1.335 / 1.330 | −0,4% | 2/4 | 9,91 / 9,73 | 12,90 / 12,14 | 2,070 / 2,050 |
| Detalhe | 1.961 / 2.173 | +10,8% | 3/4 | 7,07 / 6,54 | 9,19 / 8,48 | 1,217 / 1,044 |
| Misto | 1.680 / 1.742 | +3,7% | 2/4 | 8,20 / 8,05 | 10,28 / 10,50 | 1,467 / 1,382 |

## Onde o tempo mudou

Na lista, o tempo SQL da autorização por requisição caiu de 0,413 para 0,319 ms. No detalhe, a instrução combinada caiu de 0,614 para 0,504 ms. Ambas melhoraram nos quatro pares. A regressão de p95 do controle anterior com quatro tipos de detalhe não se repetiu na mediana dos produtos isolados. O conjunto de recursos e os pesos de perfis diferem entre esses ensaios.

Na busca por SKU, a autorização caiu de 0,421 para 0,368 ms. A contagem e a leitura da página juntas passaram de 0,980 para 1,005 ms por requisição, mesmo com um único resultado. As variações de vazão por par foram −30,2%, −10,2%, +10,6% e +19,1%. Não há evidência consistente de perda causada pela autorização. Priorizar a análise dos planos de contagem e leitura com mais produtos antes de alterar índices ou filtros.

## Latência dentro da carga mista

| Operação | p95 (ms) | p99 (ms) |
|---|---:|---:|
| Lista | 8,33 / 8,30 | 10,44 / 10,94 |
| Busca | 9,36 / 9,29 | 11,43 / 11,80 |
| Detalhe | 6,81 / 6,62 | 8,56 / 8,59 |

A primeira versão de cada par teve maior vazão e menores p95 e p99 na carga mista, inclusive nas três operações tomadas separadamente para os percentis. A nova versão usou menos CPU do banco nos quatro pares, com redução de 5,8% nas medianas, mas o p99 agregado subiu 2,1%. Para avaliar latência, repetir em ambiente dedicado com um controle que compare o mesmo executável nas duas posições.

## Método

Reutilizamos os [executáveis Native AOT](../roles/README.md#método-e-reprodução) do [ensaio do catálogo](../catalog/README.md#carga-e-limites). Ambos combinam autorização e detalhe em uma instrução. A versão anterior devolve uma linha por perfil e a nova devolve uma por vínculo. O banco PostgreSQL 18 descartável ficou sem cota de CPU e foi compartilhado pelas versões. O cliente, o banco e a API executaram na mesma máquina.

Mantivemos oito clientes em duas threads, quatro empresas e 12 contas. A cada ciclo de 16 posições, cada vendedor aparece duas vezes e cada proprietário e usuário com três perfis aparece uma vez. O catálogo usa oito produtos por empresa. Tratamos os pesos como hipótese de teste.

| Cenário | Operações por ciclo de uma conta | Instruções SQL por resposta |
|---|---|---:|
| Lista | Primeira página de oito produtos com tamanho de página 20 | 3 |
| Busca | Um resultado por SKU entre P1, P3, P5 e P7 | 3 |
| Detalhe | Um dos oito produtos por ID | 1 |
| Misto | Lista, detalhe, busca e detalhe | 3 ou 1 |

Cada rodada alterna qual versão começa e desloca o primeiro cenário em uma posição. Assim, cada cenário ocupa cada posição uma vez. São quatro pares por cenário, com um segundo de aquecimento e oito segundos de medição por janela. A vazão compara as medianas das quatro janelas de cada versão. Os percentis são medianas dos percentis de cada janela, calculados após reunir as amostras das duas threads. As latências incluem a descompressão no cliente.

O [cliente](../saturation/client.mjs) confere cada resposta descomprimida com a referência do usuário. O [teste](../saturation/load.mjs) valida os limites de acesso, a quantidade de instruções e as linhas devolvidas. Em [resultados por janela](results.jsonl), `latency` separa as operações, `operations` informa as contagens e `accessExecMs` soma o tempo de execução das instruções que consultam `membership_role` em `pg_stat_statements`. O teste exige uma dessas instruções por requisição. Para detalhe, esse tempo inclui a consulta ao produto. Para lista e busca, exclui a contagem e a leitura da página. A métrica inclui esperas durante a execução e não mede CPU nem o planejamento SQL.

## Reprodução

Use os [pré-requisitos do teste de saturação](../saturation/README.md#reprodução) e os caminhos absolutos dos dois executáveis em `before` e `after`. Na raiz do repositório, execute o comando abaixo.

```bash
out=$(mktemp -d)
BENCH_THREADS=2 BENCH_BASELINE=joined BENCH_DURATION_MS=8000 BENCH_WARMUP_MS=1000 \
BENCH_CONTROL=catalog BENCH_LEVELS=8 BENCH_SPLIT=1 \
bench/access/saturation/run.sh "$before" "$after" shared > "$out/results.jsonl"
```

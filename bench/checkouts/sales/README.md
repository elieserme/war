# Refatoração de pedidos de venda em 25/12/2026

Comparação local seguindo o [ensaio de caixas](../README.md). O binário de referência inclui as divisões de autenticação, plataforma e [CRUD](../crud/README.md) sobre `87bf97b7`. O candidato acrescenta a refatoração de pedidos. Ambos foram publicados em Native AOT para Linux x64. Cada versão concluiu 778 vendas, incluindo 720 cronometradas. Os totais de estoque, financeiro e auditoria coincidiram.

| Operação | Clientes | Req/s antes | Req/s depois | Variação | Pares com ganho | p50 ms antes / depois | p95 ms antes / depois | CPU ms/req antes / depois |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| /health/live | 4 | 3210,71 | 3367,61 | +0,3% | 5/8 | 0,88 / 0,86 | 2,75 / 2,64 | 0,48 / 0,46 |
| /v1/auth/me | 4 | 876,87 | 969,69 | +3,5% | 6/8 | 4,19 / 3,77 | 7,07 / 6,33 | 2,37 / 2,19 |
| /v1/products?size=20 | 4 | 1436,30 | 1438,60 | -0,3% | 4/8 | 2,44 / 2,46 | 4,33 / 4,28 | 1,30 / 1,29 |
| sale | 1 | 30,71 | 31,44 | +1,7% | 4/8 | 32,12 / 31,90 | 40,80 / 39,55 | 11,33 / 11,33 |
| sale | 4 | 34,04 | 34,71 | +2,5% | 5/8 | 113,64 / 113,96 | 129,51 / 133,00 | 11,58 / 11,67 |

Com quatro caixas, a vazão variou −7,4% quando a [referência iniciou primeiro](run1/results.jsonl) e +8,5% quando o [candidato iniciou primeiro](run2/results.jsonl). A mediana dos p95 subiu 3,49 ms no agregado. A oscilação entre as duas execuções impede atribuir um ganho de capacidade à mudança.

Para conferir os oito pares, execute `python3 -B bench/checkouts/summary.py bench/checkouts/sales/run{1,2}` na raiz.

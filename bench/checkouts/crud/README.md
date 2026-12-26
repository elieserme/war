# Divisão do CRUD em 25/12/2026

Usamos o [mesmo ensaio de caixas](../README.md) em dois binários Native AOT linux-x64. Ambos incluem a reorganização de autenticação e plataforma sobre `87bf97b7`. Apenas o segundo inclui a separação do CRUD. Cada binário concluiu 778 vendas em dois bancos descartáveis, incluindo 720 cronometradas. Os totais de estoque, recebimentos e auditoria coincidiram.

| Operação | Clientes | Req/s antes | Req/s depois | Variação | Pares com ganho | p50 ms antes / depois | p95 ms antes / depois | CPU ms/req antes / depois |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| /health/live | 4 | 3441,53 | 3241,43 | -1,8% | 4/8 | 0,86 / 0,93 | 2,46 / 2,69 | 0,45 / 0,52 |
| /v1/auth/me | 4 | 1109,20 | 1076,87 | -0,7% | 4/8 | 3,23 / 3,32 | 5,38 / 5,58 | 1,90 / 1,93 |
| /v1/products?size=20 | 4 | 1396,34 | 1413,27 | -2,4% | 2/8 | 2,53 / 2,50 | 4,26 / 4,33 | 1,34 / 1,33 |
| sale | 1 | 31,12 | 30,73 | +0,7% | 4/8 | 32,28 / 32,82 | 40,68 / 39,92 | 11,50 / 11,33 |
| sale | 4 | 33,73 | 33,29 | -0,5% | 4/8 | 115,64 / 118,43 | 128,64 / 133,08 | 11,67 / 11,92 |

Com quatro caixas a variação pareada de vazão passou de −7,1% na [primeira execução](run1/results.jsonl) para +6,8% na [segunda](run2/results.jsonl), com a ordem de inicialização invertida. As duas versões venceram quatro pares cada. O p95 agregado de quatro caixas subiu 4,44 ms. A amostra é curta e não permite atribuir uma mudança de capacidade à refatoração.

Para reconferir os oito pares na raiz, execute `python3 -B bench/checkouts/summary.py bench/checkouts/crud/run{1,2}`.

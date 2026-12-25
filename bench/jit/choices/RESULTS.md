# Decisão sobre JIT, EF e Dapper

**Recomendo manter Native AOT com Dapper.AOT no Core ativo.** Na repetição mais longa, JIT com Dapper teve quase a mesma vazão agregada nas três leituras principais (+0,9%), com pico de memória residente 48% maior. O detalhe de produto perdeu 10,6% de vazão e ultrapassou o limite de 10% proposto no piloto. O [método](README.md) explica as variantes e a reprodução.

## Controle adicional com janelas de seis segundos

Quatro pares alternados de cada rota, oito clientes, 277.031 respostas HTTP 200. No [diretório de controle](check/), previous identifica Native AOT e core identifica JIT com o mesmo acesso a dados. Para conferir os números, execute `python3 -B bench/go-core/catalog_summary.py bench/jit/choices/check`. As vazões são medianas independentes. A variação é a mediana das razões pareadas.

| Rota | AOT req/s | JIT req/s | Variação JIT | Pares vencidos pelo JIT | p95 AOT / JIT em ms |
|---|---:|---:|---:|---:|---:|
| Produtos | 1.295 | 1.394 | +1,8% | 2/4 | 10,40 / 10,15 |
| Detalhe | 2.114 | 1.871 | −10,6% | 0/4 | 6,73 / 7,75 |
| Categorias | 1.638 | 2.047 | +13,0% | 3/4 | 9,69 / 7,19 |
| Busca | 608 | 658 | +12,1% | 4/4 | 21,42 / 20,86 |

A média geométrica das quatro razões foi +3,6% para o JIT. O pico de RSS amostrado foi 163,9 MiB no AOT e 242,9 MiB no JIT. A relação entre as vazões da página de produtos variou de 0,90 a 2,10. A rodada curta favoreceu mais o JIT, inclusive no detalhe. Os resultados não sustentam uma vantagem geral de runtime. A decisão pode mudar se a carga real for dominada por busca e categorias ou surgir uma dependência importante de JIT.

## Interpretação dos quatro experimentos

1. **JIT com Dapper.** A série curta indicou +19,5% nas três leituras principais. A repetição acima reduziu a estimativa para +0,9%. Nas vendas de um item, o JIT ganhou os quatro pares da série curta, com +4,7% de vazão pareada. Cada uma das três bases de vendas terminou com 310 vendas e R$ 6.200,00, incluindo preparação e aquecimento. As 600 vendas medidas retornaram HTTP 201.
2. **EF direto.** O EF com o mecanismo genérico perdeu 22,1% frente ao JIT com Dapper na série curta. As projeções especializadas reduziram CPU nas três rotas em relação ao EF genérico. A vazão pareada mudou −3,8% e o EF direto venceu apenas 6 de 15 pares. A variação da própria busca em SQL reforça a incerteza de diferenças pequenas. Não há evidência suficiente para reescrever os demais cadastros.
3. **Autorização.** Compartilhar uma conexão entre a consulta de vínculo e a leitura manteve as duas consultas no detalhe. A vazão pareada mudou −5,1% em relação ao EF direto. O tempo sequencial caiu, mas a vantagem não se repetiu em concorrência. Preservar a consulta a cada requisição e a revogação imediata. Manter RLS e a cobertura de auditoria existentes. Não foram avaliadas mudanças de políticas nesta série.
4. **CPU e SQL.** Na listagem de produtos o EF direto consumiu 1,910 s de CPU da API por mil requisições contra 1,554 s no JIT com Dapper. Neste último, o PostgreSQL gastou em média 156 µs no vínculo e 340 µs no conjunto das instruções para 2.789 µs de tempo HTTP sequencial. As estatísticas contam instruções, inclusive contexto, e não viagens de rede. A prioridade de investigação é separar espera por conexão, transporte, materialização e JSON com rastreamento de requisições. O perfil não permite identificar a função mais cara.

As tabelas seguintes pertencem à série de cinco variantes, com janelas de dois segundos. Os resultados locais com catálogo pequeno não estimam capacidade em produção nem medem o esforço de manutenção. A comparação com Go está em [ensaio separado](../GO.md).

## Leituras

249165 respostas HTTP 200. Medianas de cinco janelas por rota e variante.

| Req/s | native | dapper | pooled | direct | shared |
|---|---:|---:|---:|---:|---:|
| products | 813,9 | 1507,1 | 1012,0 | 1107,8 | 1164,7 |
| product | 1533,4 | 1961,3 | 1540,0 | 1704,3 | 1451,0 |
| categories | 1375,6 | 1779,4 | 1250,5 | 1320,0 | 1184,8 |
| search | 489,8 | 587,6 | 526,7 | 494,1 | 523,8 |

| p95 em ms | native | dapper | pooled | direct | shared |
|---|---:|---:|---:|---:|---:|
| products | 16,771 | 9,800 | 14,988 | 12,183 | 12,451 |
| product | 9,923 | 8,168 | 10,560 | 8,378 | 10,931 |
| categories | 11,056 | 8,484 | 12,096 | 11,143 | 12,072 |
| search | 23,734 | 24,778 | 23,000 | 24,279 | 23,018 |

| CPU da API em segundos por mil requisições | native | dapper | pooled | direct | shared |
|---|---:|---:|---:|---:|---:|
| products | 2,356 | 1,554 | 2,312 | 1,910 | 1,868 |
| product | 1,195 | 1,073 | 1,271 | 1,225 | 1,158 |
| categories | 1,340 | 1,249 | 1,848 | 1,602 | 1,689 |
| search | 2,426 | 2,195 | 2,260 | 2,374 | 2,313 |

## Variação da vazão por par

Mediana das razões dentro da rodada. O agregado inclui as três rotas alteradas. Busca é um controle.

| Variante / referência | products | product | categories | search | Média geométrica | Vitórias em 15 |
|---|---:|---:|---:|---:|---:|---:|
| dapper / native | 44,4% | 11,8% | 5,7% | -10,7% | 19,5% | 12 |
| pooled / dapper | -35,3% | -5,7% | -22,7% | -18,1% | -22,1% | 2 |
| direct / pooled | -2,6% | -1,0% | -7,6% | 2,7% | -3,8% | 6 |
| shared / direct | 5,1% | -15,8% | -3,5% | 4,5% | -5,1% | 6 |
| shared / dapper | -27,2% | -21,1% | -26,0% | -9,9% | -24,8% | 3 |

## SQL e memória

Microssegundos médios por requisição, incluindo planejamento e execução SQL. HTTP inclui cliente Python e leitura do JSON.

| Variante | Rota | Chamadas SQL | Vínculo | SQL total | HTTP |
|---|---:|---:|---:|---:|---:|
| native | product | 3,0 | 191,2 | 275,0 | 2207,7 |
| native | products | 4,0 | 168,4 | 370,2 | 2993,2 |
| native | categories | 4,0 | 173,5 | 247,4 | 2285,3 |
| dapper | product | 3,0 | 170,9 | 251,5 | 2317,0 |
| dapper | products | 4,0 | 156,0 | 339,7 | 2789,1 |
| dapper | categories | 4,0 | 183,1 | 265,8 | 2224,8 |
| pooled | product | 2,0 | 225,2 | 313,7 | 3303,5 |
| pooled | products | 3,0 | 241,8 | 521,5 | 5384,8 |
| pooled | categories | 3,0 | 337,0 | 475,8 | 5056,1 |
| direct | product | 2,0 | 301,0 | 436,2 | 3836,2 |
| direct | products | 3,0 | 228,4 | 474,7 | 4489,4 |
| direct | categories | 3,0 | 191,8 | 287,7 | 3168,5 |
| shared | product | 2,0 | 174,7 | 237,2 | 2320,5 |
| shared | products | 3,0 | 210,7 | 413,1 | 3911,6 |
| shared | categories | 3,0 | 170,1 | 241,2 | 2858,2 |

| Pico RSS em MiB | native | dapper | pooled | direct | shared |
|---|---:|---:|---:|---:|---:|
| Leituras | 166,1 | 247,3 | 282,3 | 303,3 | 294,9 |

## Vendas com um item


| Variante | Vendas/s | p50 ms | p95 ms |
|---|---:|---:|---:|
| native | 32,89 | 30,42 | 44,24 |
| dapper | 34,48 | 29,32 | 40,93 |
| pooled | 28,60 | 34,40 | 49,72 |

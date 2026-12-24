# Core e backend-ef arquivado em 23/12/2026

O Core teve maior vazão em sete das oito consultas e menor latência mediana nos cinco
tamanhos de venda avaliados. A diferença mais expressiva nas escritas apareceu em pedidos
de 500 itens, com 879 ms no Core e 4.091 ms no backend-ef. Em pedidos de 50 itens,
a diferença de 1,9% foi pequena para a amostra.

A listagem de vendas foi a exceção nas leituras. O backend-ef serviu 44,4 requisições/s
e o Core 42,2, mesmo com a resposta menor do Core. Cada resposta incluiu 2.000 itens.
Vale medir separadamente o carregamento dos itens e a serialização dessa rota.

## Vendas concluídas em dinheiro

Os pares de valores seguem a ordem Core / backend-ef. A última coluna mostra a variação da mediana do Core em relação ao backend-ef.

| Itens | p50 (ms) | p95 (ms) | Bytes por resposta | Variação p50 |
|---:|---:|---:|---:|---:|
| 1 | 23,50 / 35,66 | 34,00 / 43,38 | 1632 / 1894 | -34,1% |
| 10 | 45,06 / 48,44 | 48,81 / 62,37 | 5094 / 6913 | -7,0% |
| 50 | 116,94 / 119,16 | 128,93 / 144,49 | 20535 / 29274 | -1,9% |
| 100 | 190,11 / 278,01 | 208,04 / 309,83 | 39840 / 57229 | -31,6% |
| 500 | 879,48 / 4090,62 | 1173,98 / 5566,34 | 195042 / 281631 | -78,5% |

## Consultas autenticadas com quatro clientes

Valores na ordem Core / backend-ef. A razão é a vazão do Core dividida pela do backend-ef.

| Consulta | Req/s | Razão | p50 (ms) | p95 (ms) | Bytes por resposta |
|---|---:|---:|---:|---:|---:|
| Perfil | 1572,1 / 568,2 | 2,77× | 2,20 / 5,97 | 4,85 / 12,68 | 534 / 534 |
| Produtos | 1808,5 / 244,4 | 7,40× | 1,99 / 18,25 | 3,82 / 32,19 | 13971 / 13978 |
| Produto por ID | 1533,1 / 195,1 | 7,86× | 2,45 / 18,82 | 4,10 / 31,61 | 697 / 697 |
| Saldos de estoque | 1183,0 / 99,4 | 11,90× | 3,30 / 38,79 | 4,43 / 52,24 | 7818 / 10596 |
| Vendas | 42,2 / 44,4 | 0,95× | 89,11 / 86,62 | 128,27 / 115,39 | 796823 / 1144583 |
| Venda por ID | 1023,0 / 292,2 | 3,50× | 3,69 / 13,22 | 6,11 / 17,79 | 1631 / 1892 |
| Títulos financeiros | 847,8 / 217,2 | 3,90× | 4,59 / 18,04 | 6,62 / 24,23 | 20732 / 23043 |
| Resumo de caixa | 702,8 / 208,1 | 3,38× | 5,24 / 18,54 | 8,79 / 28,36 | 311 / 606 |

## Método

O teste local em Linux x64 usou .NET SDK 11.0.101 e PostgreSQL 18. O Core foi publicado
em Release Native AOT a partir da árvore local sobre `e8d3dffe`, com as otimizações de vendas
e estoque ainda sem commit. O [backend-ef](../../archive/backend-ef/README.md), arquivado em
`b0c2682e`, foi publicado sem mudanças em Release JIT. Cada API usou o próprio banco vazio
no mesmo servidor, com seu schema original, índices e usuário de aplicação. O backend-ef
manteve suas políticas de segurança por linha. A autorização para as migrations históricas
foi específica para o banco descartável desta execução.

O [cliente Python](compare.py) usa HTTP local, conexões persistentes e dados sintéticos.
O cronômetro inclui a leitura do corpo inteiro. A preparação, a autenticação, a validação
do JSON e a criação do catálogo ficam fora da duração de cada venda. No backend-ef, que
iniciou sem conta e sem forma de pagamento, o teste cadastrou ambas antes de abrir o caixa.
As APIs receberam os mesmos produtos com 1.000 unidades cada, preço de R$ 10 e custo de R$ 4.

1. Com 100 produtos, o cliente concluiu uma venda inicial de um item. Para cada tamanho de
   1, 10, 50 e 100 itens distintos, concluiu cinco vendas de aquecimento e mediu outras 20
   por versão. O cliente enviou um pedido por vez, alternando a ordem das APIs a cada par.
   Os pedidos usam `POST /v1/sales-orders`, conclusão imediata e pagamento em dinheiro.
   Cada venda medida exigiu HTTP 201, ID distinto, status concluído, quantidade de itens, custo,
   valor pago, total e sessão de caixa corretos.
2. As leituras usaram a base com 101 vendas e 4.026 itens por API. Cada rota teve um segundo
   de aquecimento por API e quatro rodadas de dois segundos por versão, com quatro conexões
   concorrentes. Cada conexão fez uma requisição adicional antes da janela cronometrada.
   A ordem das APIs foi invertida a cada rodada. Cada leitura medida exigiu HTTP 200 e corpo
   não vazio. Os números da tabela são as medianas dos quatro resultados de cada métrica.
3. Depois das leituras, o catálogo cresceu para 500 produtos. Repetimos o protocolo de vendas
   com 500 itens e conferimos novamente os bancos.

Os oito GETs em `/v1` foram `auth/me`, `products?size=20`, `products/{id}`,
`stock/balances?size=20`, `sales-orders?size=20&sort=-number`, `sales-orders/{id}`,
`financial-titles?size=20` e `cash-sessions/{id}/summary`. O detalhe da venda usa o pedido
inicial de um item. A listagem traz os últimos 20 pedidos de 100 itens nas duas APIs.
A ordenação explícita evita comparar páginas com quantidades de itens diferentes.

Os números medem as implementações completas, incluindo modelos de dados, autorização,
consultas e serialização. O volume de resposta varia por API. Não é possível atribuir as
diferenças exclusivamente a AOT, JIT ou EF. As janelas curtas, o uso de uma máquina compartilhada
e a amostra de 20 vendas por tamanho limitam a precisão, sobretudo no p95.

## Conferência dos resultados

As 82.814 leituras medidas retornaram HTTP 200 com conteúdo. Em cada API houve 100 vendas
medidas com HTTP 201, 25 de aquecimento e uma inicial. Os bancos coincidiram nas duas
conferências independentes por SQL.

| Indicador por API | Antes das leituras | Após as vendas de 500 itens |
|---|---:|---:|
| Vendas concluídas | 101 | 126 |
| Itens e movimentos de venda | 4.026 | 16.526 |
| Recebimentos | 101 | 126 |
| Total vendido e recebido | R$ 40.260 | R$ 165.260 |
| Custo das saídas | R$ 16.104 | R$ 66.104 |
| Produtos com saldo | 100 | 500 |
| Unidades restantes | 95.974 | 483.474 |

## Reprodução

Use apenas duas instâncias locais descartáveis já preparadas, sem dados de clientes.
O teste cria usuários, produtos, movimentos e vendas reais dentro desses bancos e exige
bancos vazios com seus respectivos schemas. O cliente não executa migrations. A preparação
histórica depende de autorização específica conforme o [AGENTS.md](../../AGENTS.md).
Não conecte as APIs a provedores externos.

Na raiz do repositório, com o Core na porta 18367 e o backend-ef na 18368, execute

```sh
python3 -B bench/ef/compare.py --core 18367 --ef 18368 > resultados.jsonl
```

Para conferir os totais, use as variáveis de ambiente do PostgreSQL para apontar o
`psql` para o servidor descartável, com acesso de leitura aos dois bancos de teste.

```sh
psql -X -v ON_ERROR_STOP=1 -d core_bench -f bench/ef/verify-core.sql
psql -X -v ON_ERROR_STOP=1 -d ef_bench -f bench/ef/verify-ef.sql
```

As [medições HTTP](../results/core-vs-ef-2026-12-23/results.jsonl) contêm as latências
individuais de vendas e os agregados de cada rodada de leitura. As chaves `p50`, `p95`
e `ms` usam milissegundos. Nas vendas, `rps` é o inverso da média do tempo HTTP.
Nas leituras, representa a vazão conjunta dos quatro clientes.

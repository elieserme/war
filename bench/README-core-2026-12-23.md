# Core antes e depois da otimização de acesso e baixa em 23/12/2026

A consulta de acesso passou de **0,633 para 0,187 ms por verificação** no PostgreSQL, redução de 70%. A referência acumulou 40.258,22 ms em 63.584 verificações e a nova versão acumulou 11.914,23 ms em 63.798 verificações. A diferença de contagem corresponde ao perfil inicial da nova versão, incluído após o último reinício dos contadores.

Nas vendas a vazão melhorou nas duas séries e o p95 caiu. No detalhe do produto o ganho foi mais claro nos pares curtos. A lista de produtos apresentou resultados opostos nas duas séries, com queda nos pares longos. O gráfico teve p95 maior nas duas séries. A variabilidade e o compartilhamento da máquina com o cliente e o banco limitam a conclusão sobre as leituras.

Os dois bancos terminaram com 545 vendas, receita de R$ 10.900,00 e o mesmo saldo em dinheiro. Os 321 testes da suíte do Core passaram em PostgreSQL 18, incluindo a remoção de permissões em uma sessão ativa e o vínculo da taxa e da baixa à parcela da venda. A matriz de rotas dos clientes também passou.

| Cenário | Pares | Req/s antes | Req/s depois | p95 antes (ms) | p95 depois (ms) | Variação de vazão | Pares com ganho |
|---|---:|---:|---:|---:|---:|---:|---:|
| Produto | 4 | 1135,25 | 1126,70 | 13,46 | 14,52 | +2,0% | 2/4 |
| Lista | 4 | 1000,60 | 884,85 | 14,25 | 18,80 | -13,1% | 1/4 |
| Gráfico | 4 | 1069,40 | 961,30 | 14,16 | 15,41 | +3,4% | 2/4 |
| Venda | 4 | 22,55 | 25,45 | 63,78 | 52,74 | +12,8% | 3/4 |
| Produto | 12 | 936,90 | 1101,45 | 15,29 | 14,15 | +16,9% | 10/12 |
| Lista | 12 | 1120,25 | 1252,35 | 11,80 | 11,25 | +9,5% | 9/12 |
| Gráfico | 12 | 1380,80 | 1169,60 | 8,73 | 11,12 | -0,7% | 6/12 |
| Venda | 12 | 37,20 | 38,90 | 31,23 | 29,37 | +3,5% | 8/12 |

## Método

O binário de referência foi o Core de `fa7c7721` usado no [comparativo com Go](README-go-vs-core-2026-12-23.md). O segundo binário inclui a consulta única de acesso e o lote financeiro para pagamentos imediatos. Ambos são Native AOT .NET 11 em Linux x64. SHA-256 da nova publicação `6ee5d5003f11203341ac555eb4cdacc5e14b089c0165490e08a9c3ca8ae3a4b1`.

No mesmo i5-1035G7, usamos PostgreSQL 18 com `pg_stat_statements` em contêiner descartável. Criamos duas cópias da mesma base com uma empresa, 100 produtos com estoque, um caixa aberto e 100 vendas em dinheiro de R$ 20,00. Os processos receberam carga alternadamente. O cliente Python usou HTTP local persistente sem compressão, com oito clientes para leitura e um para concluir vendas. O cliente leu o corpo inteiro. Os números absolutos não são comparáveis aos do gerador Go do ensaio anterior.

As colunas de vazão e p95 são medianas de rodadas. A variação é a mediana das variações de vazão dentro dos pares. A última coluna conta os pares em que a nova versão processou mais pedidos por segundo. As rotas são detalhe de um produto, lista de 20 produtos, gráfico de vendas e criação de uma venda concluída com duas unidades e pagamento em dinheiro.

- [Quatro pares longos](results/core-2026-12-23/long.csv) alternaram os binários após os quatro cenários. Cada leitura teve 120 chamadas de aquecimento e 2.800 medidas. Cada lote de escrita teve 60 vendas.
- [Doze pares curtos](results/core-2026-12-23/short.csv) alternaram os binários a cada cenário. Houve um par de aquecimento e depois 720 chamadas de leitura ou 15 vendas por rodada. Com 15 vendas o p95 é sensível a poucas amostras.
- O perfil inicial usou 200 consultas de produto e 10 vendas por versão, além da autenticação e preparação. A soma do tempo de execução das consultas de acesso no PostgreSQL caiu de 107,09 para 36,64 ms em 214 verificações. Esse tempo exclui rede e planejamento. A versão anterior executava quatro instruções em um único lote por verificação. A nova executa uma instrução, sem cache entre requisições.

## Segunda rodada de otimização em produtos e painel

A referência desta rodada já inclui as otimizações de acesso e baixa financeira da primeira. O novo binário Native AOT Linux x64 tem SHA-256 `50a253b0a6613f654336312b0e5585452c6dd7b224ff4b3f96b9c0da50f5f5d3`.

| Rota | Req/s antes | Req/s depois | p95 antes (ms) | p95 depois (ms) | Variação de vazão por par | Pares com ganho |
|---|---:|---:|---:|---:|---:|---:|
| Resumo do painel | 818,05 | 1.004,90 | 13,57 | 11,84 | +23,8% | 10/10 |
| Busca por SKU | 1.630,20 | 1.826,10 | 8,74 | 8,78 | +13,7% | 10/10 |
| Gráfico de vendas | 1.122,10 | 1.221,70 | 11,96 | 11,16 | +4,7% | 8/10 |
| Lista de produtos | 1.066,25 | 1.103,00 | 12,69 | 12,57 | +1,9% | 7/10 |
| Produto por ID | 1.876,15 | 1.748,00 | 8,34 | 8,73 | −0,9% | 5/10 |

Os [dez pares por rota](results/core-2026-12-23/catalog-dashboard.csv) alternaram a ordem das versões. Cada janela teve 560 leituras com oito clientes Python em HTTP local persistente, sem compressão. Um par adicional de aquecimento ficou fora da tabela. As colunas de req/s e p95 usam medianas independentes. A variação usa a mediana das razões por par, descontando 100%.

Os binários leram o mesmo banco descartável com 200 produtos, 300 vendas de R$ 20,00 e uma empresa. A lista pediu 20 itens. A busca consultou um SKU existente. O teste comparou o JSON das duas versões em cada rota. No ranking, 100 produtos empataram e a nova consulta desempata pelo ID. Conferimos dez produtos distintos por resposta, cada um com seis unidades e R$ 60,00 em vendas, além da igualdade dos demais campos do resumo.

O PostgreSQL registrou 6.161 execuções por versão de cada uma das consultas abaixo, incluindo aquecimento e conferência. Os tempos são acumulados e excluem planejamento, rede e processamento na API.

| Consulta | Antes (ms) | Depois (ms) |
|---|---:|---:|
| Ranking de produtos | 23.205,16 | 11.941,96 |
| Busca por SKU | 3.827,78 | 483,29 |
| Gráfico de vendas | 4.765,01 | 4.031,97 |
| Produto por ID | 659,46 | 296,86 |

Os ganhos mais consistentes ocorreram no resumo e na busca por SKU. O detalhe consumiu menos tempo no banco e teve p95 HTTP maior. A variação dos pares não permite afirmar ganho de ponta a ponta nessa rota. A busca usa a normalização em maiúsculas aplicada pelo cadastro e pela importação de compras. Dados históricos inseridos fora desses fluxos precisam ter a mesma normalização para a comparação por igualdade.

A suíte do Core passou nos 321 testes em PostgreSQL 18, sem casos ignorados. A verificação da matriz de rotas dos clientes e a publicação Native AOT Linux x64 também passaram.

## Terceira rodada de otimização em JSON e métricas HTTP

A referência é a publicação da segunda rodada. A nova publicação Native AOT Linux x64 tem SHA-256 `f851558431bf51cac7387e95eff230df6de203b150b2dad19d14589ab6c6c56f`. Os resultados CRUD passaram a reutilizar buffers limpos após o fim da escrita HTTP. Buffers acima de 128 KiB ficam fora do pool. O histograma de duração atualiza uma faixa por requisição e soma as faixas durante a exportação para o Prometheus.

### Alocação de memória na serialização

| Resposta | JSON em bytes | Bytes alocados antes | Bytes alocados depois | Redução | Tempo antes em µs | Tempo depois em µs |
|---|---:|---:|---:|---:|---:|---:|
| Detalhe | 696 | 1.440 | 416 | 71,1% | 4,90 | 5,03 |
| Lista de 20 | 13.961 | 17.216 | 416 | 97,6% | 65,00 | 60,76 |
| Lista de 100 | 69.881 | 84.416 | 416 | 99,5% | 310,75 | 307,29 |

O [ensaio isolado](results/core-2026-12-23/json-allocation.csv) executou o resultado CRUD com objetos de produto já carregados, `DefaultHttpContext` e `Stream.Null`. Usou .NET 11 Release JIT com compilação em camadas desabilitada. Medimos o tempo e os bytes alocados na thread com `GC.GetAllocatedBytesForCurrentThread`. Cada bloco processou 20 mil produtos. Seis pares de processos alternaram a ordem de execução. Descartamos o primeiro bloco de cada tamanho por processo e usamos a mediana dos 30 restantes por versão.

Esses números excluem consulta ao banco, autenticação, transporte e compressão. Medem alocação após aquecimento. Os buffers retidos pelo processo continuam ocupando memória, portanto a redução não expressa uma queda equivalente no RSS.

### Carga HTTP

O [teste HTTP](results/core-2026-12-23/json-http.csv) usou os binários nativos, PostgreSQL 18, uma empresa e 120 produtos sintéticos. O cliente Python usou oito conexões persistentes locais e comparou o corpo de cada resposta com a referência, descomprimindo gzip quando solicitado. O p95 inclui descompressão no cliente. O número de bytes no CSV é o tamanho descomprimido. Cada cenário teve um par de aquecimento fora dos resultados.

| Cenário | Pares | Req/s antes | Req/s depois | p95 antes (ms) | p95 depois (ms) | Variação por par | Pares com ganho |
|---|---:|---:|---:|---:|---:|---:|---:|
| Detalhe | 10 | 1531,75 | 1456,25 | 10,74 | 11,66 | -0,1% | 5/10 |
| 20 produtos | 10 | 999,30 | 1029,90 | 14,32 | 14,63 | +5,3% | 7/10 |
| 20 produtos com gzip | 10 | 1324,30 | 1296,20 | 9,93 | 10,49 | -2,0% | 2/10 |
| 100 produtos | 10 | 1013,20 | 1030,80 | 12,53 | 12,43 | +0,0% | 5/10 |
| 100 produtos com gzip | 10 | 798,65 | 833,45 | 18,20 | 17,38 | -4,2% | 2/10 |
| 20 produtos com gzip | 16 | 1176,70 | 1075,40 | 12,12 | 13,63 | +3,7% | 10/16 |
| 100 produtos com gzip | 16 | 645,50 | 617,65 | 20,13 | 21,24 | -3,3% | 5/16 |

A série de dez pares usou 560 chamadas por janela no detalhe e nas listas de 20 e 288 nas listas de 100. A repetição de 16 pares inverteu as portas e a ordem inicial, com 960 e 640 chamadas por janela para 20 e 100 produtos com gzip. A variação de vazão é a mediana das razões dentro de cada par. As colunas absolutas usam medianas independentes.

As 96.320 respostas medidas tiveram corpos idênticos aos da referência. A redução das alocações foi consistente. A vazão HTTP variou conforme o tamanho da resposta e a compressão. Com 100 produtos e gzip, a vazão caiu nas duas séries. A versão com pool mantém um custo de limpeza do buffer que precisa ser medido separadamente antes de atribuir a ele a variação.

A suíte do Core passou nos 324 testes sem casos ignorados. Os casos novos verificam o isolamento de duas respostas com escrita pendente nos status 200 e 201 e os limites do histograma, incluindo a faixa acima de dez segundos. A matriz de rotas dos clientes também passou.

## Quarta rodada de otimização na leitura de páginas

Comparamos o binário da terceira rodada com a publicação Native AOT Linux x64 de SHA-256 `6bcea448b6a94212c3ac99b872467046b460701c24710b82478b4d0b1355c092`. Mantivemos a compressão gzip original. Um ensaio com `GZipStream` no nível 1 comparou as estratégias padrão e fixa. Ambas produziram 1.312 bytes para a página de 20 produtos e 4.981 para 100, sem diferença consistente de tempo.

A API passou a preencher o mesmo objeto para cada linha das listas de produtos e dos cadastros sem processamento adicional. Cada linha é serializada antes de reutilizar o objeto. O buffer é exclusivo da requisição e a conexão é liberada antes do envio HTTP. O custo dessa escolha é manter a conexão durante a serialização dessas linhas. Listas que precisam de dados relacionados mantêm registros separados.

### Consulta e serialização

| Produtos | Bytes alocados antes | Bytes alocados depois | Redução | Tempo antes em µs | Tempo depois em µs |
|---|---:|---:|---:|---:|---:|
| 20 | 27.297 | 18.408 | 32,6% | 407,22 | 401,60 |
| 100 | 93.998 | 45.942 | 51,1% | 1.076,18 | 1.148,80 |

A [medição no processo](results/core-2026-12-23/page-alloc.csv) executou o endpoint de produtos com um contexto de usuário já autenticado, PostgreSQL 18 e saída para `Stream.Null` em .NET 11 Release JIT. O ensaio inclui as consultas de contagem e página, a leitura das linhas, os cabeçalhos de paginação e a geração do JSON. Exclui compressão, transporte e autenticação. As alocações são a diferença de `GC.GetTotalAllocatedBytes(true)` no processo dividida pelo número de chamadas. Foram quatro pares de processos em ordem alternada, com um bloco de aquecimento e quatro blocos medidos de 120 chamadas por tamanho. A tabela mostra as medianas de 16 blocos por versão. A terceira rodada isolou apenas a serialização e por isso as alocações não são diretamente comparáveis.

### Solicitações HTTP

Na [série inicial](results/core-2026-12-23/page-http.csv), oito clientes Python fizeram 800 chamadas por janela para 20 produtos e 480 para 100. Na [repetição](results/core-2026-12-23/page-repeat.csv), invertemos as portas e a ordem inicial e aumentamos para 1.080 e 720 chamadas por janela. Os binários alternaram a cada par com uma rodada adicional de aquecimento por cenário. Ambos acessaram a mesma base descartável de 120 produtos. O cliente conferiu os bytes do JSON com a resposta da versão anterior, incluindo a descompressão nos cenários gzip.

| Cenário | Pares | Req/s antes | Req/s depois | p95 antes (ms) | p95 depois (ms) | Variação por par | Pares com ganho |
|---|---:|---:|---:|---:|---:|---:|---:|
| 20 produtos | 12 | 1.752,55 | 1.619,05 | 7,79 | 8,20 | −9,4% | 3/12 |
| 20 produtos com gzip | 12 | 1.450,85 | 1.405,55 | 7,92 | 8,29 | +1,5% | 6/12 |
| 100 produtos | 12 | 1.371,05 | 1.400,60 | 8,69 | 8,03 | +1,3% | 8/12 |
| 100 produtos com gzip | 12 | 1.154,10 | 1.177,30 | 9,63 | 9,28 | +1,4% | 6/12 |
| 20 produtos | 16 | 1.837,75 | 1.766,95 | 7,19 | 7,61 | −1,6% | 6/16 |
| 100 produtos com gzip | 16 | 901,60 | 911,70 | 12,63 | 12,29 | −0,9% | 6/16 |

As colunas absolutas são medianas independentes. A variação é a mediana das razões de vazão calculadas dentro dos pares. A mudança reduziu as alocações, mas não mostrou ganho consistente de vazão HTTP. As páginas de 20 sem compressão perderam vazão nas duas séries. O ganho inicial de 100 produtos com gzip não se repetiu. Os dois testes usam a versão com pool como referência e não demonstram recuperação da queda da terceira rodada.

As 119.040 respostas medidas passaram na comparação byte a byte. A suíte do Core passou nos 325 testes em PostgreSQL 18, sem falhas ou casos ignorados. O teste novo confrontou listas com leituras individuais para proprietário e vendedor, com campos opcionais, custos protegidos, página vazia e cabeçalhos. A matriz de rotas e a publicação Native AOT Linux x64 também passaram.

# Core Native AOT e API Go arquivada em 24/12/2026

O Go teve **1,80× a vazão do Core nas oito consultas principais** e venceu 31 dos 32 pares. Por rodada, as médias geométricas foram 1,84×, 1,75×, 1,62× e 1,98×. O detalhe de produto teve a maior diferença do grupo, com 2,79× e respostas de 731 bytes nas duas APIs.

Em **vendas concluídas**, o Go atingiu 80,6 vendas/s e o Core 35,8 vendas/s. A mediana das razões foi 2,26×. A latência mediana foi de 12,26 ms no Go e 25,63 ms no Core. O p95 foi de 16,58 ms e 37,31 ms, respectivamente.

As 104 janelas de consulta e login somaram 546.469 respostas HTTP 200, sendo 377.604 no Go e 168.865 no Core. O pico de memória residente amostrado a cada 100 ms foi de 304,8 MiB no Go e 229,5 MiB no Core. Não houve erros nas janelas medidas. A conexão ociosa do cliente de escrita falhou durante o primeiro aquecimento. Repetimos a etapa de vendas com bases novas e conexões novas.

No [ensaio anterior](README-go-vs-core-2026-12-23-optimized.md), as razões foram 1,58× nas consultas e 2,78× nas vendas. As taxas absolutas de vendas caíram nas duas APIs. A mudança na razão, por si só, não demonstra ganho ou regressão do Core.

## Consultas principais

Os valores são medianas de quatro rodadas. As colunas duplas seguem a ordem **Go / Core**. A razão Go ÷ Core é a mediana das razões de vazão de cada par e pode diferir da divisão das duas medianas. O resumo das oito consultas usa a média geométrica dessas razões, com o mesmo peso por rota. A CPU inclui apenas o processo da API. O tamanho corresponde ao corpo lido pelo cliente.

| Cenário | Req/s Go | Req/s Core | Go ÷ Core | p50 ms | p95 ms | CPU s/1.000 | Bytes |
|---|---:|---:|---:|---:|---:|---:|---:|
| Produtos | 2.742,1 | 1.775,9 | 1,48× | 2,64 / 4,08 | 5,02 / 7,50 | 1,051 / 1,411 | 14.651 / 14.651 |
| Busca por `pro` | 1.269,8 | 1.009,6 | 1,25× | 6,01 / 7,71 | 9,38 / 11,51 | 1,074 / 1,673 | 14.651 / 14.651 |
| Detalhe do produto | 6.998,9 | 2.447,8 | 2,79× | 0,96 / 2,89 | 2,25 / 5,78 | 0,280 / 0,981 | 731 / 731 |
| Categorias | 4.534,1 | 2.336,5 | 1,87× | 1,59 / 3,06 | 3,28 / 5,87 | 0,545 / 1,043 | 3.621 / 3.621 |
| Parceiros | 2.675,0 | 1.649,6 | 1,67× | 2,70 / 4,45 | 4,87 / 8,05 | 0,895 / 1,511 | 8.951 / 8.951 |
| Caixas | 5.890,3 | 2.483,2 | 2,38× | 1,17 / 2,89 | 2,52 / 5,53 | 0,336 / 0,991 | 433 / 430 |
| Gráfico de vendas | 4.997,1 | 2.291,0 | 2,21× | 1,41 / 3,08 | 2,80 / 6,09 | 0,426 / 1,003 | 1.416 / 1.416 |
| Ordens de serviço | 1.142,7 | 912,7 | 1,28× | 6,72 / 8,52 | 10,07 / 12,54 | 2,432 / 2,648 | 34.202 / 34.022 |

## Outros cenários

As respostas diferem em conteúdo e tamanho. O painel do Go cobriu o dia e o do Core cobriu 30 dias. A consulta de relatórios lista o catálogo, sem gerar PDFs. O login inclui a verificação da senha.

| Cenário | Req/s Go | Req/s Core | Go ÷ Core | p50 ms | p95 ms | CPU s/1.000 | Bytes |
|---|---:|---:|---:|---:|---:|---:|---:|
| Vendas | 1.267,3 | 1.060,8 | 1,14× | 5,90 / 7,31 | 9,99 / 10,94 | 2,473 / 2,238 | 31.682 / 32.662 |
| Títulos | 1.926,4 | 1.358,2 | 1,44× | 3,84 / 5,57 | 6,63 / 8,91 | 1,571 / 1,845 | 19.632 / 20.732 |
| Resumo do painel | 1.524,3 | 1.197,6 | 1,29× | 4,94 / 6,41 | 8,07 / 9,69 | 0,696 / 1,438 | 1.560 / 2.167 |
| Catálogo de relatórios | 13.563,2 | 2.875,0 | 4,73× | 0,48 / 2,50 | 1,18 / 4,86 | 0,106 / 0,818 | 16.523 / 16.983 |
| Login | 42,1 | 43,3 | 0,98× | 181,98 / 177,83 | 289,68 / 269,74 | 93,159 / 79,765 | 1.529 / 1.573 |

## Vendas concluídas

Cada API terminou com 310 vendas e R$ 6.200,00 em vendas em dinheiro, incluindo preparação e aquecimento. Nas 400 operações medidas, verificamos HTTP 201, IDs distintos dentro de cada base, estado concluído, total, valor pago e vínculo ao caixa aberto. Conferimos o valor acumulado no caixa após cada lote.

| Lote | Ordem | Vendas/s Go | Vendas/s Core | Go ÷ Core | p95 Go em ms | p95 Core em ms |
|---|---|---:|---:|---:|---:|---:|
| 1 | Go, Core | 86,8 | 36,0 | 2,41 | 15,74 | 36,50 |
| 2 | Core, Go | 76,4 | 37,7 | 2,03 | 17,41 | 35,27 |
| 3 | Go, Core | 78,1 | 35,6 | 2,19 | 17,69 | 38,12 |
| 4 | Core, Go | 83,1 | 35,6 | 2,34 | 15,29 | 40,45 |

## Como reproduzir a carga

- Linux x64, Intel Core i5-1035G7, oito processadores lógicos. Cliente, APIs e PostgreSQL 18.7 na mesma máquina. HTTP local com conexão persistente, sem TLS. Somente uma API recebeu carga por vez.
- Árvore local sobre `fd8f6a60`, incluindo as alterações pendentes de Npgsql e Dapper.AOT. Core .NET 11 Native AOT Linux x64, com DbUp na inicialização. Go 1.27.5 e Fiber v3 compilados em `archive/api` com `CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -mod=readonly -o go-api ./cmd/decisao`. Jobs desligados, e-mail simulado e armazenamento em memória.
- Dois bancos novos no mesmo contêiner descartável, com papel de aplicação sem superusuário. Para Go, carregamos `prelude.sql`, `schema.sql`, as 173 permissões do catálogo e um plano padrão. Usamos `MIGRATE_AT_START=false` no Go. Cada API manteve seu próprio esquema e controles de acesso.
- Uma empresa sintética por banco, 20 categorias, 40 parceiros, 40 ordens de serviço, um caixa aberto e 100 produtos a R$ 10,00 com estoque inicial de 100 unidades cada. Criamos 100 vendas concluídas de R$ 20,00 e conferimos 100 títulos, 100 vendas e R$ 2.000,00 no caixa antes de executar `VACUUM ANALYZE` em cada banco.
- Quatro pares com o [gerador de carga](load2/main.go), Go primeiro nas rodadas 1 e 3 e Core primeiro nas rodadas 2 e 4. Opções `-c 8 -time 2s -endpoints products,search,product,categories,partners,cash,chart,service-orders,sales,titles,dashboard,reports,signin`. Login de preparação fora do tempo medido. Até 160 chamadas ou dois segundos de aquecimento por cenário. Cada cliente espera a resposta completa antes de enviar a próxima requisição.
- Em outra execução com os mesmos binários e bases recriadas, um cliente Python por API enviou vendas sequenciais em `POST /v1/sales-orders`, com `complete=true`, duas unidades de um produto e pagamento em dinheiro de R$ 20,00. Alternamos os produtos em ciclo. Dez vendas de aquecimento por API e quatro pares de 50 vendas por API, na mesma ordem alternada. O tempo inclui a montagem da requisição, a leitura e a validação da resposta.
- As janelas curtas e a carga da máquina influenciam os resultados. O ensaio mede um catálogo pequeno e um caixa por vez. Não estima a capacidade de produção com várias lojas. Também não exercita o extrato nem a DRE alterados na última otimização.

## Evidências

[Rodadas Go](results/go-vs-core-2026-12-24/go.jsonl), [rodadas Core](results/go-vs-core-2026-12-24/core.jsonl) e [vendas por lote](results/go-vs-core-2026-12-24/writes.jsonl). Os arquivos de leitura seguem a ordem das rodadas.

SHA-256 dos executáveis medidos

- Go `03b0268ae91c49bc9cde41f2f3ae36c7b60c1f4bc81821efa94cf48a89264eed`
- Core `dbf76763b96053aa742138687f4e41ae5e3c95efc28764e1e105f8028604cd5f`

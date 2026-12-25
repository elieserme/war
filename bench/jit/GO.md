# Go arquivado e Core JIT com EF Core em 25/12/2026

O Go atingiu **1,83× a vazão do JIT nas oito leituras principais**, vencendo 29 dos 32 pares. As razões por rodada foram 1,67×, 1,71×, 1,86× e 2,19×. Na conclusão de vendas o Go venceu os quatro lotes, com mediana de 1,81×. A diferença em detalhe de produto merece investigação. A CPU do processo por mil requisições nessa rota foi quase quatro vezes maior no JIT. O ensaio compara as APIs completas e não isola o custo do ORM.

As 104 janelas somaram 378.103 respostas HTTP 200. O pico de memória residente amostrado foi de 304,2 MiB no Go e 345,9 MiB no JIT. As 400 vendas medidas retornaram HTTP 201. Incluindo preparação e aquecimento, cada caixa fechou a medição com 310 vendas e R$ 6.200,00.

As colunas duplas seguem a ordem Go / JIT. A última linha mede vendas concluídas por segundo.

| Cenário | Req/s Go | Req/s JIT | Go ÷ JIT | p50 ms | p95 ms | CPU s/1.000 | Bytes |
|---|---:|---:|---:|---:|---:|---:|---:|
| Produtos | 2.227,6 | 955,7 | 2,11× | 3,03 / 7,30 | 7,24 / 13,40 | 1,096 / 2,263 | 14.651 / 14.651 |
| Busca por `pro` | 893,4 | 516,7 | 1,66× | 8,36 / 14,74 | 15,21 / 24,32 | 1,258 / 2,356 | 14.651 / 14.651 |
| Detalhe do produto | 4.626,7 | 1.543,4 | 3,01× | 1,18 / 4,63 | 4,68 / 9,71 | 0,336 / 1,332 | 731 / 731 |
| Categorias | 2.440,4 | 1.268,6 | 2,09× | 2,59 / 5,71 | 7,60 / 11,47 | 0,700 / 1,841 | 3.621 / 3.621 |
| Parceiros | 1.548,8 | 1.302,5 | 1,22× | 4,40 / 5,67 | 9,93 / 10,38 | 1,143 / 1,518 | 8.951 / 8.951 |
| Caixas | 3.915,0 | 1.689,1 | 2,31× | 1,45 / 4,10 | 5,31 / 9,10 | 0,388 / 1,151 | 433 / 430 |
| Gráfico de vendas | 3.602,5 | 1.717,2 | 2,15× | 1,67 / 4,04 | 5,49 / 9,02 | 0,470 / 1,132 | 1.416 / 1.416 |
| Ordens de serviço | 747,7 | 752,0 | 0,96× | 10,24 / 10,39 | 16,99 / 16,14 | 2,851 / 2,684 | 34.202 / 34.022 |
| Vendas | 986,9 | 948,1 | 1,05× | 7,34 / 8,18 | 15,65 / 12,98 | 2,734 / 2,210 | 31.682 / 32.662 |
| Títulos | 1.104,9 | 979,6 | 1,09× | 6,54 / 7,54 | 13,49 / 13,34 | 2,145 / 1,996 | 19.632 / 20.732 |
| Resumo do painel | 1.022,0 | 867,9 | 1,21× | 7,31 / 8,92 | 12,87 / 14,26 | 0,826 / 1,697 | 1.560 / 2.167 |
| Catálogo de relatórios | 9.052,9 | 2.135,4 | 4,56× | 0,56 / 3,26 | 2,54 / 7,62 | 0,122 / 0,777 | 16.523 / 16.983 |
| Login | 27,6 | 26,7 | 1,04× | 274,41 / 277,72 | 439,69 / 434,66 | 106,866 / 102,644 | 1.529 / 1.573 |
| Venda concluída | 28,0 | 15,8 | 1,81× | 32,68 / 60,83 | 61,32 / 98,16 | — | — |

## Método

Comparação HTTP direta entre o [protótipo híbrido com pool](README.md) e o executável Go do [ensaio com Native AOT](../README-go-vs-core-2026-12-25.md). O [executor](../go-core/run.sh) criou bancos separados por API em PostgreSQL 18.7 descartável e repetiu a preparação em bancos novos para as vendas. O Go recebeu seu schema declarativo com migrations desativadas. O JIT aplicou sua migration inicial EF com as políticas opcionais de RLS inativas.

O [cliente](../go-core/measure.py) preparou 100 produtos, 20 categorias, 40 parceiros, 40 ordens de serviço, 100 vendas e um caixa em cada banco. Foram quatro pares alternados por cenário, oito clientes concorrentes nas leituras e login, janelas de dois segundos após aquecimento. Para as vendas, um cliente concluiu quatro lotes de 50 vendas por API depois de dez aquecimentos. Cada venda teve duas unidades de um produto e pagamento de R$ 20,00 em dinheiro, sem emissão fiscal.

O Core usa EF nas páginas simples de produtos e categorias e no detalhe do produto. A busca por texto mantém o caminho SQL. A venda combina consultas EF com gravações especializadas. O catálogo de relatórios apenas lista relatórios. O resumo do painel usa períodos diferentes e os corpos de algumas rotas diferem. As oito primeiras rotas formam o agregado. A média geométrica dá o mesmo peso à mediana das razões de cada rota. A razão pareada pode diferir da divisão das medianas de vazão.

## Reprodução

Após publicar o JIT conforme o [preparo](README.md), execute na raiz com Go disponível e o mesmo diretório de trabalho. Consulte os identificadores dos binários no [ensaio Go](../README-go-vs-core-2026-12-25.md) e na [avaliação JIT](RESULTS.md).

```bash
(cd archive/api && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -mod=readonly -o "$work/go-api" ./cmd/decisao)
(cd bench/load2 && go build -o "$work/load2" .)
unset JIT_FORCE_RLS JIT_NO_POOL
bash bench/go-core/run.sh go "$work/go-api" "$work/out/Decisao.Core.Api" "$work/load2" "$work/gojit"
python3 -B bench/go-core/summary.py "$work/gojit"
```

Para validar os [dados salvos](../results/go-vs-jit-2026-12-25/), use `python3 -B bench/go-core/summary.py bench/results/go-vs-jit-2026-12-25`. O nome `core` identifica o JIT nesta série.

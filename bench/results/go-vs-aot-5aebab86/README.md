# Go arquivado e Core Native AOT em 25/12/2026

O Go venceu os 32 pares das oito rotas principais. A razão agregada de vazão foi de 2,26× e as médias geométricas por rodada foram 2,76×, 2,65×, 2,05× e 2,03×. Nas vendas concluídas a mediana das razões foi 2,16×. O pico amostrado de RSS foi de 305,2 MiB no Go e 230,2 MiB no Core.

Repetição do [protocolo Go](../../README-go-vs-core-2026-12-25.md) com o mesmo Go e load2, substituindo o Core pelo [binário Native AOT dos quatro experimentos](../../jit/choices/README.md) da referência 5aebab86. SHA-256 do AOT `ac216339b55ef6c559cfb775900bdb04506360380ff65211509704eee6c42d2f`. Para validar os arquivos, execute `python3 -B bench/go-core/summary.py bench/results/go-vs-aot-5aebab86` na raiz.

O [executor](../../go-core/run.sh) usou PostgreSQL 18.7 descartável, bases distintas, políticas opcionais de RLS do Core inativas, 100 produtos e oito clientes. As 104 janelas de dois segundos somaram 576.698 respostas HTTP 200. Na fase de escrita um cliente concluiu 200 vendas medidas em cada API, todas com HTTP 201. Cada base terminou com 310 vendas e R$ 6.200,00 em caixa incluindo preparação e aquecimento, sem emissão fiscal.

As colunas duplas seguem a ordem Go / Core. Vazões são medianas de quatro janelas e razões são medianas das divisões pareadas. O agregado usa a média geométrica das razões das oito primeiras rotas. O catálogo não gera PDFs. O resumo do painel usa períodos diferentes. Os números representam as implementações completas neste ambiente local. Não isolam o custo da linguagem ou do runtime.

| Cenário | Req/s Go | Req/s Core | Go ÷ Core | p50 ms | p95 ms | CPU s/1.000 | Bytes |
|---|---:|---:|---:|---:|---:|---:|---:|
| Produtos | 2.999,5 | 1.693,7 | 1,70× | 2,47 / 4,27 | 4,29 / 7,86 | 0,996 / 1,454 | 14.651 / 14.651 |
| Busca por `pro` | 1.413,8 | 719,4 | 1,68× | 5,38 / 10,86 | 8,71 / 15,11 | 1,023 / 2,134 | 14.651 / 14.651 |
| Detalhe do produto | 7.734,2 | 2.309,2 | 3,36× | 0,94 / 3,16 | 1,76 / 5,72 | 0,280 / 1,018 | 731 / 731 |
| Categorias | 6.554,1 | 2.125,2 | 3,05× | 1,13 / 3,52 | 2,23 / 6,02 | 0,395 / 1,173 | 3.621 / 3.621 |
| Parceiros | 3.322,5 | 1.652,4 | 1,91× | 2,14 / 4,39 | 4,23 / 8,04 | 0,720 / 1,439 | 8.951 / 8.951 |
| Caixas | 6.962,8 | 2.023,5 | 3,33× | 1,04 / 3,56 | 2,11 / 7,01 | 0,285 / 1,210 | 433 / 430 |
| Gráfico de vendas | 5.430,4 | 2.115,5 | 2,61× | 1,33 / 3,40 | 2,72 / 6,43 | 0,406 / 1,064 | 1.416 / 1.416 |
| Ordens de serviço | 1.298,3 | 983,3 | 1,41× | 5,80 / 7,87 | 9,39 / 12,08 | 2,211 / 2,707 | 34.202 / 34.022 |
| Vendas | 1.669,4 | 1.048,2 | 1,59× | 4,50 / 7,02 | 7,35 / 12,61 | 2,051 / 2,462 | 31.682 / 32.662 |
| Títulos | 2.284,6 | 1.215,3 | 1,87× | 3,27 / 6,25 | 5,67 / 10,27 | 1,432 / 2,017 | 19.632 / 20.732 |
| Resumo do painel | 1.535,9 | 1.070,4 | 1,45× | 4,73 / 7,04 | 8,94 / 11,80 | 0,695 / 1,580 | 1.560 / 2.167 |
| Catálogo de relatórios | 11.148,8 | 3.089,4 | 3,61× | 0,58 / 2,33 | 1,49 / 4,93 | 0,123 / 0,663 | 16.523 / 16.983 |
| Login | 52,3 | 37,8 | 1,38× | 149,24 / 196,16 | 261,21 / 328,04 | 81,838 / 85,030 | 1.529 / 1.573 |
| Venda concluída | 81,7 | 37,9 | 2,16× | 11,86 / 25,00 | 16,72 / 36,19 | — | — |

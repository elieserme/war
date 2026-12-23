# QuestPDF integrado ao Core em 23/12/2026

O QuestPDF reduziu o p50 nos 68 cenários de PDF da comparação com Typst. A diferença foi maior nas tabelas curtas. A mediana do tamanho médio por cenário caiu de 135.205 para 35.518 bytes. O ganho justifica manter a [opção de compilação](../core/README.md#opção-questpdf-para-tabelas) para avaliação. A API padrão continua usando Typst.

## Tempo de resposta e vazão

Em cada rodada foram 12.240 chamadas medidas, incluindo 1.360 PDFs. As 204 combinações tiveram o mesmo número de amostras e de linhas nas duas rodadas. As verificações de resposta passaram. A tabela mostra as medianas das métricas dos 34 cenários por formato e concorrência, com peso igual por cenário.

| Formato | Clientes | p50 Typst (ms) | p50 QuestPDF (ms) | p95 Typst (ms) | p95 QuestPDF (ms) | Req/s Typst | Req/s QuestPDF |
|---|---:|---:|---:|---:|---:|---:|---:|
| PDF | 1 | 246,35 | 25,26 | 276,88 | 28,37 | 3,98 | 38,77 |
| PDF | 4 | 342,27 | 36,65 | 558,78 | 48,41 | 10,15 | 98,65 |
| JSON | 1 | 4,02 | 4,50 | 5,56 | 6,38 | 236,16 | 206,29 |
| JSON | 4 | 5,57 | 6,84 | 8,16 | 8,80 | 694,10 | 564,79 |
| CSV | 1 | 3,86 | 4,72 | 5,01 | 6,42 | 257,68 | 202,11 |
| CSV | 4 | 5,66 | 6,77 | 7,38 | 8,49 | 661,76 | 582,24 |

JSON e CSV ficaram mais lentos nesta rodada. Esses formatos não chamam os geradores de PDF. A ordem fixa, o intervalo entre medições e a carga local impedem atribuir a diferença à mudança do gerador.

## PDFs com quatro clientes

| Relatório | Linhas | p95 Typst (ms) | p95 QuestPDF (ms) |
|---|---:|---:|---:|
| Lista de preços | 120 | 281,75 | 63,50 |
| DRE de 365 dias | 13 | 604,88 | 23,61 |
| Títulos de 365 dias | 365 | 1.318,42 | 253,45 |
| Pedidos de 365 dias | 730 | 1.500,61 | 541,39 |
| Movimentações de 365 dias | 1.090 | 2.372,35 | 735,69 |

## CPU e memória

Com quatro clientes a mediana do tempo de CPU por PDF caiu de 336,75 para 35,00 ms, incluindo os processos filhos já coletados. A mediana da memória residente da API no fim das janelas de PDF subiu de 177,84 para 401,91 MiB. O Typst executa em processos separados cuja memória fica fora dessa métrica. O QuestPDF roda dentro da API. A diferença de memória dos processos principais não mede a diferença de memória total dos dois sistemas.

O maior RSS registrado ao fim de uma janela na nova rodada foi 524,26 MiB. O Linux registrou um pico de 535,27 MiB no processo do Core durante toda a execução, incluindo preparação e validação. Dimensionar a memória com testes prolongados e volume realista antes de escolher limites de concorrência em produção.

## Execução

[Resultados HTTP do QuestPDF](results/reports-2026-12-23/core-questpdf.jsonl) e [referência anterior do Typst](results/reports-2026-12-23/core.jsonl). Ambas as rodadas usam [o mesmo cliente e a mesma carga](reports/README.md), PostgreSQL 18 descartável e dados sintéticos. O build do QuestPDF usa .NET 11 Native AOT Linux x64 em Development e licença de avaliação. SHA-256 do executável `a54e5b1c40f90b854a8079d18792948d4f95dea58ffaf605ba2ecb090a716d17`.

A referência mede Typst com as fontes do host. O QuestPDF usa Lato distribuída com a biblioteca e reaproveita o processo da API. A consulta e a formatação são compartilhadas. O teste aqueceu o renderizador antes das janelas e cobriu 30, 90 e 365 dias nos nove relatórios por período. As datas de conclusão e movimentação se concentram no dia da carga. A amostra mais extensa tem 1.090 linhas. Não extrapolar para o limite de 20 mil.

A comparação usa rodadas em horários distintos. Variações do host afetam todas as medições. O benchmark HTTP não isola o tempo do gerador e não compara o QuestPDF à configuração do Typst com fontes restritas. Veja também o [teste isolado dos geradores](README-reports-2026-12-23.md).

## Verificações

- Build Release e publicação Native AOT sem avisos. Suíte completa com QuestPDF em PostgreSQL 18, 329 testes aprovados e nenhum ignorado. O teste nativo passou com Podman. A aplicação recusou licença ausente, desconhecida e de avaliação em Production.
- Revisão visual das 16 primeiras páginas dos PDFs sintéticos da API e conferência automática da numeração das 115 páginas. Os pedidos de venda e as movimentações exibiram os 730 códigos de venda. Os pedidos totalizaram R$ 7.300,00. A paginação pode mudar em relação ao Typst.
- Build de retorno ao padrão sem o pacote QuestPDF e 19 testes de relatórios, documentos auxiliares e logo aprovados. As prévias fiscais continuam com o template Typst. Esta rodada cobre geração local e não inclui emissão nem homologação.
- A [D56](../docs/architecture/DECISIONS.md) mantém a escolha do gerador na compilação. Antes de distribuir, verificar licença, ARM64, impressão nos dispositivos de destino e consumo sob carga prolongada com dados maiores.

## p95 por cenário com QuestPDF

Cada par mostra um e quatro clientes, nessa ordem.

| Relatório | Dias | Linhas | JSON (ms) | CSV (ms) | PDF (ms) |
|---|---:|---:|---:|---:|---:|
| price-list | — | 120 | 2,49 / 5,76 | 2,97 / 4,33 | 30,88 / 63,50 |
| stock-position | — | 120 | 4,47 / 4,68 | 3,38 / 3,40 | 46,84 / 80,00 |
| stock-valuation | — | 120 | 5,18 / 6,99 | 3,84 / 4,69 | 36,48 / 65,06 |
| low-stock | — | 60 | 5,88 / 7,61 | 5,67 / 7,89 | 24,22 / 46,47 |
| inventory-count-sheet | — | 120 | 4,22 / 5,94 | 3,17 / 4,31 | 71,54 / 50,34 |
| aging | — | 1 | 5,48 / 7,02 | 4,82 / 5,56 | 10,43 / 12,97 |
| cash-session | — | 1 | 5,20 / 6,73 | 4,07 / 6,22 | 9,09 / 12,16 |
| stock-movements | 30 | 1090 | 21,76 / 66,62 | 32,02 / 54,60 | 327,02 / 698,73 |
| stock-movements | 90 | 1090 | 31,01 / 61,36 | 29,28 / 58,33 | 318,26 / 732,65 |
| stock-movements | 365 | 1090 | 26,53 / 48,28 | 23,42 / 52,52 | 310,13 / 735,68 |
| abc-curve | 30 | 120 | 7,99 / 36,48 | 7,62 / 12,24 | 49,05 / 94,08 |
| abc-curve | 90 | 120 | 8,53 / 12,10 | 8,16 / 11,75 | 49,37 / 98,69 |
| abc-curve | 365 | 120 | 8,13 / 11,97 | 7,72 / 10,73 | 51,41 / 83,05 |
| sales | 30 | 120 | 9,29 / 21,93 | 11,22 / 12,87 | 45,55 / 67,05 |
| sales | 90 | 120 | 7,74 / 10,73 | 7,95 / 12,52 | 46,01 / 72,31 |
| sales | 365 | 120 | 12,65 / 13,44 | 8,65 / 12,09 | 46,03 / 77,74 |
| sales-orders | 30 | 60 | 4,70 / 5,90 | 4,28 / 4,82 | 25,87 / 41,72 |
| sales-orders | 90 | 180 | 6,25 / 8,38 | 6,40 / 8,33 | 62,39 / 112,85 |
| sales-orders | 365 | 730 | 13,49 / 29,53 | 14,80 / 34,72 | 204,47 / 541,39 |
| commissions | 30 | 1 | 7,03 / 20,67 | 6,44 / 8,77 | 13,52 / 16,92 |
| commissions | 90 | 1 | 6,51 / 10,23 | 6,51 / 8,97 | 13,26 / 17,59 |
| commissions | 365 | 1 | 6,88 / 9,21 | 6,48 / 8,66 | 13,12 / 17,39 |
| service-orders | 30 | 1 | 2,18 / 3,04 | 2,20 / 3,10 | 8,88 / 10,26 |
| service-orders | 90 | 1 | 2,18 / 3,82 | 2,09 / 2,94 | 8,08 / 10,63 |
| service-orders | 365 | 1 | 2,37 / 3,38 | 2,39 / 3,37 | 8,39 / 10,66 |
| financial-titles | 30 | 30 | 4,88 / 6,50 | 5,07 / 6,53 | 19,26 / 30,15 |
| financial-titles | 90 | 90 | 5,66 / 7,79 | 6,08 / 7,31 | 35,42 / 65,54 |
| financial-titles | 365 | 365 | 8,02 / 12,22 | 8,30 / 13,72 | 106,66 / 253,45 |
| cash-flow | 30 | 1 | 4,14 / 5,03 | 3,96 / 4,32 | 9,40 / 12,30 |
| cash-flow | 90 | 1 | 3,36 / 4,71 | 3,27 / 4,20 | 9,79 / 11,87 |
| cash-flow | 365 | 1 | 3,30 / 5,21 | 3,42 / 4,55 | 9,77 / 18,53 |
| dre | 30 | 13 | 9,24 / 13,62 | 8,35 / 12,16 | 16,20 / 24,82 |
| dre | 90 | 13 | 8,53 / 12,65 | 8,50 / 12,64 | 16,46 / 23,33 |
| dre | 365 | 13 | 8,54 / 13,41 | 8,49 / 12,88 | 17,67 / 23,61 |

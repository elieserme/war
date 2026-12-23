# Relatórios do Core em 23/12/2026

## Decisão recomendada

Vale testar uma exceção para QuestPDF nos relatórios tabulares. O protótipo sustentou 3,86 vezes a vazão do Typst com fontes limitadas. A adoção depende de validar o resultado visual, a licença e a integração na API. A [regra do Core](../core/AGENTS.md) continua exigindo Typst. Nenhuma mudança foi feita no renderizador ativo ou nos documentos fiscais.

## Comparação isolada de PDF

Mediana em milissegundos de oito gerações após aquecimento. Cada coluna usa o mesmo JSON sintético e fontes DejaVu Sans. O Typst inicia um processo por arquivo, como no Core. Os dois programas .NET reutilizam o processo e carregam as fontes na inicialização. A comparação inclui leitura do JSON e escrita do PDF. Exclui rede, autenticação, banco e preparação do JSON.

| Gerador | 1 linha | 120 linhas | 1.090 linhas | Páginas com 1.090 linhas | PDFs/s com 4 tarefas e 1.090 linhas |
|---|---:|---:|---:|---:|---:|
| [Typst 0.15.1](results/reports-2026-12-23/typst.jsonl) com fontes do host e pasta explícita | 154,92 | 225,52 | 758,99 | 21 | — |
| Typst com busca limitada à pasta e fontes embutidas | 18,48 | 88,42 | 624,55 | 21 | 3,39 |
| [PDFsharp/MigraDoc 6.2.4](results/reports-2026-12-23/migradoc.jsonl) | 2,29 | 20,77 | 218,42 | 26 | 5,40 |
| [QuestPDF 2026.9.2](results/reports-2026-12-23/questpdf.jsonl) | 2,47 | 16,31 | 131,45 | 26 | 13,08 |

- Quatro tarefas geraram 24 arquivos por implementação após aquecimento. Os 72 arquivos passaram na verificação de códigos em ordem, acentuação, cabeçalho e rodapé. A paginação diferente exige revisão visual. O pico de memória residente dos processos isolados foi de 126,88 MiB para QuestPDF e 256,59 MiB para MigraDoc. Não medimos o pico agregado dos processos Typst.
- Em uma única execução com inicialização do processo, QuestPDF levou 91,14, 104,61 e 230,66 ms nos três volumes. A vantagem em documentos pequenos depende da reutilização do processo. O MigraDoc levou 36,56, 62,54 e 256,07 ms.
- O QuestPDF publicou sem avisos em Native AOT Linux x64. O MigraDoc publicou com avisos IL2104 em duas bibliotecas. Não validamos Linux arm64 nem o carregamento das dependências nativas do QuestPDF no mesmo processo do Core.
- É possível reduzir o custo fixo do Typst limitando a busca de fontes. O ensaio alternou a ordem das duas configurações e confirmou igualdade do texto extraído e da paginação. O host tinha 961 entradas no fontconfig. A [imagem do Core](../core/Dockerfile) instala DejaVu e precisa de medição própria antes de estimar o ganho em produção.
- O QuestPDF foi usado em [modo de avaliação](https://www.questpdf.com/license/configuration.html). O [guia de licenças](https://www.questpdf.com/license/guide.html) prevê até 60 dias de avaliação interna para organizações que não se qualificam para Community. A categoria de pequena empresa exige receita bruta anual consolidada inferior a US$ 1 milhão no último exercício encerrado. A elegibilidade da empresa não foi verificada.

## API atual com Typst

O [ensaio HTTP](results/reports-2026-12-23/core.jsonl) concluiu 12.240 chamadas medidas em 204 combinações dos 16 relatórios, sem falha nas verificações de resposta. Os números abaixo são medianas dos percentis de cada um dos 34 cenários, com o mesmo peso por cenário.

| Formato | p50 com 1 cliente | p95 com 1 cliente | p50 com 4 clientes | p95 com 4 clientes |
|---|---:|---:|---:|---:|
| JSON | 4,02 ms | 5,56 ms | 5,57 ms | 8,16 ms |
| CSV | 3,86 ms | 5,01 ms | 5,66 ms | 7,38 ms |
| PDF | 246,35 ms | 276,88 ms | 342,27 ms | 558,78 ms |

Linux x64, .NET 11 Native AOT, PostgreSQL 18 descartável, HTTP local sem compressão e Typst com as fontes do host. O binário do Core tem o mesmo SHA-256 da [comparação anterior](README-go-vs-core-2026-12-23-optimized.md). Esta rodada mede a geração dos relatórios. O teste anterior media o catálogo.

A carga usa datas históricas de emissão e vencimento. As movimentações e conclusões registradas no dia do teste aparecem nos três períodos. Os totais de linhas incluem saldos e agrupamentos do servidor. As amostras não estimam a capacidade de produção. Veja [método, limites e reprodução](reports/README.md).

Durante a preparação inicial, uma venda com `offlineAt` em `-03:00` retornou HTTP 500. O Npgsql recusou o deslocamento na gravação de timestamptz. Reiniciamos em outra base com os instantes em UTC. Essa falha de escrita permanece fora do escopo das medições de relatórios.

## p95 por cenário

Cada par mostra um e quatro clientes, nessa ordem.

| Relatório | Dias | Linhas | JSON (ms) | CSV (ms) | PDF (ms) |
|---|---:|---:|---:|---:|---:|
| price-list | — | 120 | 2,69 / 3,99 | 1,90 / 2,54 | 287,14 / 281,75 |
| stock-position | — | 120 | 2,27 / 3,73 | 2,50 / 2,55 | 304,50 / 438,12 |
| stock-valuation | — | 120 | 3,93 / 6,52 | 3,47 / 4,65 | 351,84 / 375,58 |
| low-stock | — | 60 | 8,48 / 4,51 | 2,76 / 4,04 | 266,62 / 301,35 |
| inventory-count-sheet | — | 120 | 2,16 / 4,04 | 1,46 / 2,65 | 315,72 / 310,88 |
| aging | — | 1 | 4,72 / 7,53 | 3,54 / 3,40 | 203,50 / 302,68 |
| cash-session | — | 1 | 5,05 / 8,78 | 5,39 / 4,77 | 208,10 / 328,53 |
| stock-movements | 30 | 1090 | 17,53 / 35,08 | 23,18 / 45,51 | 976,17 / 1963,87 |
| stock-movements | 90 | 1090 | 24,04 / 55,45 | 27,21 / 52,45 | 1249,92 / 2615,19 |
| stock-movements | 365 | 1090 | 20,94 / 49,95 | 22,65 / 54,25 | 1271,76 / 2372,34 |
| abc-curve | 30 | 120 | 5,36 / 8,99 | 6,62 / 8,72 | 350,55 / 592,73 |
| abc-curve | 90 | 120 | 8,32 / 11,55 | 8,97 / 9,33 | 558,90 / 1112,18 |
| abc-curve | 365 | 120 | 6,28 / 9,51 | 6,31 / 10,87 | 357,86 / 533,30 |
| sales | 30 | 120 | 7,72 / 10,48 | 6,78 / 9,14 | 247,17 / 437,06 |
| sales | 90 | 120 | 6,34 / 9,42 | 7,46 / 11,68 | 379,25 / 659,59 |
| sales | 365 | 120 | 8,67 / 11,93 | 8,04 / 11,64 | 334,93 / 720,72 |
| sales-orders | 30 | 60 | 4,82 / 5,61 | 4,26 / 5,54 | 400,62 / 764,56 |
| sales-orders | 90 | 180 | 7,31 / 9,52 | 7,71 / 8,30 | 622,77 / 752,13 |
| sales-orders | 365 | 730 | 13,18 / 30,20 | 17,36 / 39,05 | 1282,24 / 1500,61 |
| commissions | 30 | 1 | 5,31 / 8,80 | 5,06 / 8,27 | 174,45 / 554,14 |
| commissions | 90 | 1 | 4,91 / 6,84 | 4,80 / 6,61 | 221,59 / 324,50 |
| commissions | 365 | 1 | 4,37 / 6,78 | 4,95 / 8,14 | 176,38 / 298,31 |
| service-orders | 30 | 1 | 1,68 / 1,98 | 1,28 / 1,54 | 170,39 / 350,22 |
| service-orders | 90 | 1 | 1,18 / 2,00 | 1,06 / 1,54 | 168,57 / 468,87 |
| service-orders | 365 | 1 | 1,24 / 1,53 | 1,07 / 1,47 | 170,22 / 480,38 |
| financial-titles | 30 | 30 | 5,75 / 4,98 | 4,36 / 4,91 | 195,49 / 590,99 |
| financial-titles | 90 | 90 | 8,02 / 5,94 | 3,97 / 6,06 | 364,19 / 585,52 |
| financial-titles | 365 | 365 | 5,96 / 10,39 | 8,17 / 9,32 | 498,79 / 1318,42 |
| cash-flow | 30 | 1 | 2,78 / 3,00 | 2,11 / 2,81 | 232,32 / 334,78 |
| cash-flow | 90 | 1 | 4,03 / 5,54 | 3,73 / 4,96 | 214,06 / 609,80 |
| cash-flow | 365 | 1 | 3,93 / 4,60 | 3,57 / 5,20 | 215,23 / 563,43 |
| dre | 30 | 13 | 9,78 / 13,51 | 9,79 / 12,05 | 228,36 / 586,89 |
| dre | 90 | 13 | 8,56 / 12,33 | 8,40 / 12,91 | 227,24 / 438,22 |
| dre | 365 | 13 | 8,97 / 13,51 | 9,46 / 12,34 | 231,73 / 604,88 |

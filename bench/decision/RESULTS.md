# Go ou Core para produção

**Recomendação de manter o Core Native AOT com Dapper.AOT e priorizar a conclusão de vendas.** A versão Go arquivada vence em vazão. Reativá-la exigiria resolver diferenças funcionais e de revogação antes de validar os clientes novamente. O ensaio não estabelece capacidade de produção, não autoriza uma implantação e não altera a D54.

## Critérios para a decisão

1. **Compatibilidade.** O OpenAPI do Core cobriu 314/314 pares de método e caminho auditados. O Go cobriu 274/314. As [40 diferenças](contracts.json) incluem devoluções de vendas e compras, transferências, inventário, cobrança e NFC-e. Os documentos servidos têm respectivamente 545 e 499 operações v1 no total. A presença de uma rota não comprova paridade do fluxo.
2. **Bloqueio externo.** Após bloquear o usuário por outra conexão, o detalhe normal respondeu 403 imediatamente no Core e 200 no Go. Após 62 segundos, ambos responderam 403. A [repetição instrumentada](block.jsonl) obteve 403 no Go ao forçar nova leitura do vínculo. O prazo observado não mede a duração exata da janela. Para o Core, preservar a verificação de sessão e as chaves de tenant e empresa. Um eventual cache distribuído precisa demonstrar que conserva o prazo exigido para revogação.
3. **Desempenho.** Na [comparação original](../results/go-vs-aot-5aebab86/README.md) o Go chegou a 2,26× nas oito consultas principais e 2,16× nas vendas. O Core usou 24,6% menos memória residente no pico amostrado. Na comparação instrumentada abaixo, o Go com cache novo por chamada caiu de 8.076 para 2.703 req/s no detalhe especializado. A razão pareada caiu de 3,49× para 1,17×. Isso identifica uma contribuição importante do cache neste cenário, sem isolar todas as diferenças de acesso. Na resposta fixa ainda houve vantagem de 2,08× para o Go.
4. **Custo de mudança.** No Core, o caminho posicional com Dapper e o Npgsql direto tiveram resultados próximos na consulta de SKU. O detalhe especializado também ficou próximo da rota normal. Esses dados não sustentam trocar o mapper ou remover o CRUD genérico em toda a API. Medir os comandos, esperas e viagens ao banco na conclusão de vendas antes de alterar as garantias transacionais.

## Como interpretar as vendas

O [Go](../../archive/api/internal/sales/sales.go) chama Complete durante Validate. O [Core](../../core/src/Decisao.Core.Api/Features/Sales/Validation/OrderHooks.cs) chama [CompleteOrderInTxAsync](../../core/src/Decisao.Core.Api/Features/Sales/Completion/CompleteOrder.cs) durante AfterCreate. O valor comparável é a soma dos três intervalos por venda, calculada antes da mediana. A linha agregada repete essas parcelas. O bloco consumiu 8,23 ms no Go e 18,98 ms no Core. A autorização ocupou 3,56% do tempo interno acumulado no Core. Otimizar apenas a autorização não resolveria o custo de gravação.

As 400 vendas medidas retornaram HTTP 201. Preparação, aquecimento e medição fecharam com 310 vendas e R$ 6.200,00 por caixa. Confira o [método](README.md), as [amostras de vendas](sales.jsonl) e as [janelas de leitura](reads.jsonl). Nos cenários fresh e uncached, a coluna Core repete access e full, respectivamente.

## Venda de um item

Medianas em ms. Os percentuais usam a soma dos tempos das etapas internas.

| Etapa | Go | Core | % Go | % Core |
|---|---:|---:|---:|---:|
| Autorização | 0,01 | 0,86 | 0,13 | 3,56 |
| Corpo, validação inicial e permissão | 0,14 | 0,07 | 1,30 | 0,33 |
| Abertura da transação | 0,19 | 0,36 | 1,82 | 1,59 |
| Validate | 7,09 | 1,82 | 60,85 | 8,02 |
| Insert | 1,21 | 3,28 | 11,88 | 14,33 |
| AfterCreate | 0,00 | 14,14 | 0,03 | 58,81 |
| Commit | 1,71 | 2,28 | 15,70 | 9,35 |
| Releitura e apresentação | 0,86 | 0,94 | 8,30 | 4,01 |
| Validate + Insert + AfterCreate | 8,23 | 18,98 | 72,76 | 81,16 |

- go com p50 HTTP de 12,29 ms e p95 de 17,21 ms.
- core com p50 HTTP de 24,80 ms e p95 de 35,27 ms.

## Leituras

1154411 respostas HTTP 200. CPU em segundos por mil respostas.

| Cenário | Req/s Go | Req/s Core | Go ÷ Core | p95 Go ms | p95 Core ms | CPU Go | CPU Core |
|---|---:|---:|---:|---:|---:|---:|---:|
| static | 19402,74 | 9664,64 | 2,08 | 0,83 | 1,91 | 0,10 | 0,35 |
| jwt | 25203,65 | 10802,28 | 2,05 | 0,57 | 1,74 | 0,08 | 0,32 |
| access | 25021,93 | 2941,38 | 8,38 | 0,60 | 4,95 | 0,09 | 0,80 |
| raw | 9954,11 | 2394,81 | 4,21 | 1,47 | 5,92 | 0,18 | 0,99 |
| mapped | 10208,53 | 2457,52 | 4,16 | 1,41 | 5,45 | 0,18 | 0,98 |
| full | 8076,33 | 2316,86 | 3,49 | 1,87 | 5,79 | 0,27 | 1,04 |
| product | 8018,00 | 2356,90 | 3,23 | 1,89 | 5,54 | 0,27 | 1,03 |
| fresh | 3392,46 | 2941,38 | 1,15 | 3,99 | 4,95 | 0,50 | 0,80 |
| uncached | 2702,75 | 2316,86 | 1,17 | 4,80 | 5,79 | 0,69 | 1,04 |

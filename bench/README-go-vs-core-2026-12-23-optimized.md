# Core após quatro rodadas de otimização e API Go arquivada

Repetição em 23/12/2026 do [benchmark inicial](README-go-vs-core-2026-12-23.md), com o Core da [quarta rodada](README-core-2026-12-23.md#quarta-rodada-de-otimização-na-leitura-de-páginas).

A razão de vazão Go ÷ Core nas oito consultas principais passou de **2,04× para 1,58×**. O Go foi mais rápido em 29 dos 32 pares e liderou pela mediana das razões nos oito cenários. O Core entregou o equivalente a 63,4% da vazão do Go nessa média, ante 49,0% na primeira execução.

Calculando a média geométrica das oito razões em cada rodada separadamente, obtivemos 1,40×, 1,73×, 1,52× e 1,64× na ordem de execução.

As 104 janelas somaram **637.389 respostas HTTP 200**. O Go respondeu a 418.378 chamadas e o Core a 219.011. Não houve erros de transporte ou leitura nessas janelas. O pico de memória residente observado a cada 100 ms foi de 316,4 MiB no Go e 218,3 MiB no Core, incluindo o login.

A vantagem do Go caiu em sete das oito consultas principais. No gráfico de vendas, a razão passou de 2,91× para 1,66×. A exceção foi a busca por produto, que passou de 1,17× para 1,23×. O detalhe de produto ainda apresentou a maior diferença do grupo, com 2,66×.

## Leitura dos resultados

As colunas duplas mostram **Go / Core**. Os valores absolutos são medianas de quatro rodadas. A razão de vazão é a mediana das razões dentro de cada par, por isso pode diferir da divisão das duas colunas de req/s. A coluna “Antes” mostra a mesma razão na execução inicial. A média geométrica atribui o mesmo peso a cada uma das oito consultas abaixo. A CPU em segundos por mil chamadas inclui apenas o processo da API. Os bytes correspondem ao corpo lido pelo cliente após a descompressão.

## Consultas principais

| Cenário | Req/s Go | Req/s Core | Go ÷ Core | Antes | p50 ms | p95 ms | p99 ms | CPU s/1.000 | Bytes |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Produtos | 3.542,7 | 2.390,4 | 1,43× | 2,02× | 2,08 / 3,17 | 3,74 / 5,19 | 4,78 / 6,50 | 0,876 / 1,259 | 14.741 / 14.741 |
| Busca por `pro` | 1.539,1 | 1.390,7 | 1,23× | 1,17× | 5,02 / 5,60 | 7,67 / 7,97 | 9,38 / 9,36 | 0,975 / 1,356 | 14.741 / 14.741 |
| Detalhe de produto | 7.735,7 | 2.673,1 | 2,66× | 3,10× | 0,97 / 2,80 | 1,59 / 4,82 | 2,02 / 6,16 | 0,280 / 1,004 | 736 / 736 |
| Categorias | 5.113,4 | 2.846,3 | 1,81× | 2,13× | 1,46 / 2,59 | 2,52 / 4,58 | 3,23 / 6,23 | 0,506 / 0,960 | 3.801 / 3.801 |
| Parceiros | 2.675,1 | 2.059,2 | 1,45× | 2,16× | 2,84 / 3,62 | 4,49 / 6,01 | 5,60 / 7,96 | 0,916 / 1,347 | 8.981 / 8.981 |
| Sessões de caixa | 5.638,3 | 3.630,7 | 1,60× | 2,19× | 1,31 / 2,08 | 2,13 / 3,37 | 3,33 / 4,21 | 0,334 / 0,771 | 433 / 430 |
| Gráfico de vendas | 5.129,0 | 3.397,5 | 1,66× | 2,91× | 1,45 / 2,21 | 2,56 / 3,55 | 3,30 / 4,49 | 0,423 / 0,815 | 1.416 / 1.416 |
| Ordens de serviço | 1.532,0 | 1.266,3 | 1,19× | 1,41× | 5,01 / 6,04 | 7,46 / 9,09 | 8,98 / 11,53 | 1,899 / 2,202 | 34.232 / 34.052 |

## Outros cenários

Os cinco cenários a seguir ficam fora da média. O login envolve verificação de senha. As quatro consultas têm diferenças de conteúdo. As vendas do Core incluem dados de devolução e os títulos preenchem o número do documento da venda. O resumo do Go cobre o dia e lista cinco produtos, enquanto o Core cobre 30 dias e lista dez. Ambos os catálogos de relatórios têm 16 entradas, com diferenças de colunas. Não houve emissão de PDF.

| Cenário | Req/s Go | Req/s Core | Go ÷ Core | Antes | p50 ms | p95 ms | p99 ms | CPU s/1.000 | Bytes |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Vendas | 1.524,1 | 1.407,2 | 1,16× | 1,31× | 5,16 / 5,38 | 8,17 / 8,45 | 10,52 / 10,66 | 1,971 / 1,893 | 31.732 / 32.712 |
| Títulos | 2.130,2 | 1.620,1 | 1,37× | 1,86× | 3,52 / 4,49 | 5,74 / 8,23 | 7,04 / 10,41 | 1,482 / 1,684 | 19.632 / 19.772 |
| Resumo do painel | 1.989,8 | 1.639,1 | 1,20× | 1,33× | 3,68 / 4,68 | 6,46 / 6,82 | 7,79 / 8,26 | 0,559 / 1,148 | 1.582 / 2.217 |
| Catálogo de relatórios | 13.473,8 | 3.453,9 | 3,82× | 5,07× | 0,49 / 2,16 | 1,20 / 3,75 | 1,86 / 4,76 | 0,111 / 0,834 | 16.523 / 16.983 |
| Login | 59,7 | 56,8 | 1,07× | 1,04× | 114,04 / 135,18 | 218,44 / 219,19 | 244,23 / 242,19 | 70,173 / 63,038 | 1.515 / 1.559 |

## Vendas concluídas com pagamento em dinheiro

As 400 vendas medidas retornaram HTTP 201 com IDs distintos dentro de cada API. Após dez vendas de aquecimento e quatro lotes de 50 por API, ambos os painéis registraram 310 vendas e saldo de R$ 6.200,00. A contagem, o total vendido e o saldo foram verificados após cada lote. O cliente executou uma venda de cada vez.

| Métrica | Go agora | Core agora | Go antes | Core antes |
|---|---:|---:|---:|---:|
| Vendas/s | 142,07 | 48,41 | 63,88 | 21,60 |
| p50 em ms | 6,45 | 18,61 | 14,75 | 38,55 |
| p95 em ms | 9,24 | 29,84 | 48,52 | 80,03 |

A mediana da razão Go ÷ Core por lote foi 2,78× nesta execução e 2,31× na anterior. O Go foi mais rápido nos quatro lotes. Embora as duas APIs tenham mais que dobrado suas taxas absolutas de escrita entre as execuções, o binário Go permaneceu igual. A variação do ambiente limita a atribuição desses ganhos às otimizações.

| Lote | Ordem | Vendas/s Go | Vendas/s Core | p95 Go em ms | p95 Core em ms |
|---|---|---:|---:|---:|---:|
| 1 | Go, Core | 140,92 | 49,18 | 9,22 | 29,09 |
| 2 | Core, Go | 143,41 | 53,33 | 9,25 | 25,08 |
| 3 | Go, Core | 143,23 | 47,64 | 9,03 | 30,60 |
| 4 | Core, Go | 92,82 | 38,58 | 13,75 | 35,76 |

## Método e limites

- Linux x64, Intel Core i5-1035G7, oito processadores lógicos e PostgreSQL 18.7 em contêiner descartável. Dois bancos separados, com o mesmo papel sem privilégios de superusuário. Aplicamos o modelo do Core com o console EF e carregamos o esquema e o catálogo de permissões da API arquivada sem executar migrações históricas.
- Uma empresa sintética por API. As verificações antes da carga confirmaram 20 categorias, 40 parceiros, 100 produtos, 100 vendas concluídas de R$ 20,00, 100 títulos, um caixa aberto e 40 ordens de serviço. Os dois painéis indicaram R$ 2.000,00 em vendas e em caixa. O gráfico de 30 dias foi idêntico. Executamos `VACUUM ANALYZE` nos dois bancos.
- [load2](load2/main.go) com oito clientes, HTTP local persistente, sem TLS, dois segundos por janela e aquecimento de até 160 chamadas ou dois segundos. A ordem foi Go/Core nas rodadas ímpares e Core/Go nas pares. Os processos ficaram ativos durante a execução, um por vez sob carga. Jobs desativados, e-mail simulado e armazenamento em memória.
- O teste de escrita usou um cliente Python após as consultas. Cada venda de duas unidades a R$ 10,00 foi concluída em uma chamada a `POST /v1/sales-orders` com `complete=true`. O tempo inclui a leitura do corpo.
- Os resultados comparam duas execuções na mesma máquina em horários diferentes. O binário Go é idêntico. Frequência de CPU, concorrência local e caches podem mudar as taxas absolutas e relativas. A comparação histórica não isola o efeito causal das alterações. A amostra não estima a capacidade em produção com múltiplos clientes e caixas concorrentes.

## Evidências

[Rodadas Go](results/go-vs-core-2026-12-23-optimized/go.jsonl), [rodadas Core](results/go-vs-core-2026-12-23-optimized/core.jsonl) e [lotes de vendas](results/go-vs-core-2026-12-23-optimized/writes.jsonl). As linhas de cada cenário seguem a ordem de execução das quatro rodadas.

- Go 1.27.5 e Fiber v3, SHA-256 `b531a5c639553df335f62eb0fb83e91398e1201600dcc4f9b55e89f371813796`.
- Core .NET 11 Native AOT Linux x64, SHA-256 `6bcea448b6a94212c3ac99b872467046b460701c24710b82478b4d0b1355c092`.

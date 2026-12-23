# Core Native AOT e API Go arquivada em 23/12/2026

O Go sustentou **2,04× a vazão do Core** na média geométrica das oito consultas da primeira tabela. A maior diferença nesse grupo ocorreu em **detalhe de produto**. O pico de memória residente observado foi de 314,1 MiB no Go e 224,3 MiB no Core, incluindo o login. A amostragem de RSS ocorreu a cada 100 ms durante as janelas de carga.

As 104 janelas de leitura e login somaram 459.932 respostas HTTP 200, sendo 328.214 no Go e 131.718 no Core. Nenhum erro de transporte ou leitura foi registrado nessas janelas.

## Consultas com resultados de tamanho e estrutura próximos

As colunas duplas apresentam **Go / Core**. A razão de vazão é calculada por par de rodadas.

| Cenário | Req/s Go | Req/s Core | Go ÷ Core | p50 ms | p95 ms | p99 ms | CPU s/1.000 | Bytes |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Produtos | 3.158,1 | 1.561,2 | 2,02× | 2,25 / 4,50 | 4,74 / 9,49 | 7,25 / 13,71 | 0,891 / 1,406 | 14.741 / 14.741 |
| Busca por pro | 998,9 | 785,8 | 1,17× | 7,26 / 9,51 | 16,19 / 17,28 | 21,09 / 21,46 | 1,293 / 1,761 | 14.741 / 14.741 |
| Detalhe de produto | 4.573,2 | 1.560,3 | 3,10× | 1,46 / 4,70 | 3,62 / 9,49 | 5,68 / 13,42 | 0,394 / 1,281 | 736 / 736 |
| Categorias | 4.086,8 | 1.786,0 | 2,13× | 1,76 / 4,02 | 4,17 / 8,39 | 6,36 / 11,42 | 0,574 / 1,180 | 3.801 / 3.801 |
| Parceiros | 2.219,7 | 1.181,9 | 2,16× | 3,12 / 6,25 | 6,76 / 11,96 | 9,14 / 16,41 | 0,918 / 1,628 | 8.981 / 8.981 |
| Sessões de caixa | 4.025,7 | 1.663,0 | 2,19× | 1,76 / 4,50 | 4,31 / 8,99 | 6,88 / 11,56 | 0,430 / 1,285 | 433 / 430 |
| Gráfico de vendas | 4.845,2 | 1.595,9 | 2,91× | 1,39 / 4,47 | 3,19 / 9,42 | 4,87 / 12,47 | 0,397 / 1,180 | 1.416 / 1.416 |
| Ordens de serviço | 1.134,7 | 840,1 | 1,41× | 6,35 / 8,87 | 12,68 / 15,38 | 16,59 / 19,34 | 2,224 / 2,792 | 34.232 / 34.052 |

## Consultas com diferenças de conteúdo e autenticação

Estes cenários ficam fora da média principal.

| Cenário | Req/s Go | Req/s Core | Go ÷ Core | p50 ms | p95 ms | p99 ms | CPU s/1.000 | Bytes |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Vendas | 1.017,0 | 743,0 | 1,31× | 6,67 / 9,94 | 15,42 / 18,67 | 21,75 / 23,57 | 2,509 / 2,808 | 31.732 / 32.712 |
| Títulos | 1.677,3 | 971,4 | 1,86× | 4,17 / 7,45 | 9,47 / 15,14 | 13,11 / 20,38 | 1,561 / 2,224 | 19.632 / 19.772 |
| Resumo do painel | 1.247,6 | 955,8 | 1,33× | 5,75 / 7,65 | 11,65 / 14,51 | 15,09 / 19,49 | 0,717 / 1,544 | 1.582 / 2.217 |
| Catálogo de relatórios | 9.924,5 | 2.204,2 | 5,07× | 0,58 / 3,24 | 1,98 / 6,84 | 3,35 / 9,93 | 0,124 / 0,939 | 16.523 / 16.983 |
| Login | 38,2 | 38,1 | 1,04× | 169,88 / 204,11 | 356,41 / 320,23 | 419,36 / 398,68 | 95,030 / 81,736 | 1.515 / 1.559 |

## Conclusão de vendas com um cliente

| Métrica | Go | Core |
|---|---:|---:|
| Vendas/s | 63,88 | 21,60 |
| p50 em ms | 14,75 | 38,55 |
| p95 em ms | 48,52 | 80,03 |

As 400 vendas medidas retornaram HTTP 201 com IDs distintos por API. Cada base terminou com 310 vendas e R$ 6.200,00 no caixa, incluindo a preparação e o aquecimento.

O Go concluiu mais vendas por segundo nos quatro pares. A variação foi grande, de 28,5 a 120,3 vendas/s no Go e de 17,8 a 39,7 no Core. O p95 do Core foi menor no segundo lote. As medianas descrevem esta execução e têm precisão limitada para prever o tempo de espera no caixa.

| Rodada | Ordem | Vendas/s Go | Vendas/s Core | p95 Go em ms | p95 Core em ms |
|---|---|---:|---:|---:|---:|
| 1 | Go, Core | 120,3 | 39,7 | 12,30 | 33,85 |
| 2 | Core, Go | 33,7 | 22,3 | 81,77 | 78,95 |
| 3 | Go, Core | 94,1 | 20,9 | 15,28 | 81,11 |
| 4 | Core, Go | 28,5 | 17,8 | 84,86 | 101,27 |

## Como ler os resultados

As colunas com dois números seguem a ordem **Go / Core**. Cada valor é a mediana de quatro rodadas. A razão Go ÷ Core usa a mediana das quatro razões de vazão de cada par, o que reduz o efeito de variações no desempenho da máquina. Por isso ela pode diferir da divisão direta das duas colunas de req/s. A média geométrica dá o mesmo peso a cada rota. Ela não representa o tráfego de uma loja.

O p95 indica o tempo em que 95% das respostas da rodada foram lidas por completo. A CPU mede segundos de processamento da API por mil respostas, sem incluir PostgreSQL e cliente. Os bytes são do corpo lido pelo cliente após descompressão automática, quando aplicável.

## Ambiente e procedimento

- Repositório em `fa7c7721`, Linux x64, Intel Core i5-1035G7, 4 núcleos e 8 threads, 31 GiB de RAM. Cliente, APIs e banco na mesma máquina. HTTP local sem TLS e com conexões persistentes. Uma API por vez recebeu carga.
- Core em .NET 11 Native AOT, publicação Linux x64 já disponível na máquina. Go 1.27.5 e Fiber v3 compilados a partir de uma cópia de `archive/api` com `CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o decisao ./cmd/decisao`. Os dois processos viram oito processadores lógicos. Jobs desligados, armazenamento em memória e e-mail simulado.
- PostgreSQL 18.7 em contêiner descartável, dois bancos e papel de aplicação sem privilégios de superusuário. O Core usou o console EF isolado. O Go usou `prelude.sql`, `schema.sql`, o catálogo de permissões do arquivo e um plano padrão. Nenhuma migração histórica foi aplicada. Cada implementação manteve seu próprio esquema e suas políticas de acesso.
- Uma empresa sintética por banco. As APIs criaram 20 categorias, 40 parceiros, 100 produtos de R$ 10,00 com 100 unidades iniciais cada, 40 ordens de serviço, um caixa aberto e 100 vendas concluídas de duas unidades em dinheiro. As vendas geraram 100 títulos. Os dois painéis confirmaram 100 vendas, R$ 2.000,00 de receita e o mesmo saldo de caixa. Executado `VACUUM ANALYZE` em ambos os bancos antes da carga.
- [Gerador de carga](load2/main.go) com `-c 8 -time 2s`, uma execução por cenário e API. Ordem Go/Core nas rodadas 1 e 3, Core/Go nas demais. Login de preparação fora da medição. Aquecimento de até 160 chamadas ou dois segundos por execução. Cada cliente inicia outra chamada assim que recebe a anterior. As requisições em andamento terminam antes de fechar a janela.
- A ferramenta passou a contar a leitura do corpo na latência, registrar falhas de leitura e encerrar o cronômetro junto com os clientes. Os números de dezembro de 2026 anteriores a este teste usaram outro ambiente e método.
- O teste de escrita ocorreu após as leituras. Um cliente Python com conexão HTTP persistente enviou `POST /v1/sales-orders` com `complete=true`, duas unidades de um produto por venda e pagamento em dinheiro de R$ 20,00. Foram dez vendas de aquecimento por API e quatro pares alternados de 50 vendas por API. O tempo por operação inclui a leitura do corpo. A vazão inclui o processamento do cliente entre chamadas. Após cada lote, o cliente conferiu a contagem, o valor das vendas e o saldo em dinheiro no painel.

## Diferenças observadas nas respostas

- Em `/v1/dashboard/summary`, o Go selecionou apenas 23/12 e retornou cinco produtos no ranking. O Core selecionou de 24/11 a 23/12 e retornou dez. O gráfico de 30 dias foi idêntico nas duas APIs.
- Nas vendas o Core incluiu `returnedAmount` e `items[].returnedQuantity`. Nos títulos o Core preencheu `documentNumber` com o código da venda, enquanto o Go retornou `null`.
- O catálogo de relatórios retornou 16 entradas nos dois casos, com diferenças nas colunas e nas regras de soma. O teste mede a listagem do catálogo, sem gerar PDF ou planilha.
- As listas paginadas pediram 20 itens e retornaram 20, exceto a consulta de caixa com uma sessão. A busca por `pro` corresponde a todos os produtos da base. A igualdade de quantidade ou tamanho não garante equivalência integral de contrato.

## Limites

A base pequena com dados em cache, a duração curta das rodadas e a disputa de CPU entre cliente, banco e APIs limitam a extrapolação. O teste não avalia múltiplos tenants sob carga, concorrência entre caixas, sincronização offline, emissão fiscal, integrações externas, falhas de rede ou estabilidade prolongada. Para estimar capacidade de produção, é preciso medir a mistura real de operações, com os volumes e limites de latência esperados.

## Evidências

- [Rodadas Go](results/go-vs-core-2026-12-23/go.jsonl), [rodadas Core](results/go-vs-core-2026-12-23/core.jsonl) e [lotes de vendas](results/go-vs-core-2026-12-23/writes.jsonl). A ordem das linhas de cada cenário identifica as rodadas de 1 a 4.
- SHA-256 do executável Go `b531a5c639553df335f62eb0fb83e91398e1201600dcc4f9b55e89f371813796`.
- SHA-256 do executável Core `4c0b54246ad331dca0e0d144ca721e36c774e597bb2efdb2de7b5e7f90d4dbef`.

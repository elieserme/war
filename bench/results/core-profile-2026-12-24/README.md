# Custo das consultas e das vendas no Core em 24/12/2026

O catálogo completo de relatórios passou a usar a mesma pré-compressão do OpenAPI. A API verifica o vínculo, a sessão e as permissões em cada requisição. Só o proprietário recebe o catálogo pré-comprimido. Para os outros usuários a API continua selecionando as entradas permitidas. A mudança afeta a listagem dos relatórios, sem alterar a geração de PDF, CSV ou JSON de cada relatório.

No estoque, uma única chave de saldo existente passa diretamente por `SELECT ... FOR UPDATE` com os filtros de tenant, empresa, depósito e produto. Se o saldo não existe, o fluxo original trata a criação concorrente. Para várias chaves permanece o bloqueio em ordem estável. Mantivemos as escritas e a auditoria de pagamentos.

## Leituras

Foram 161.735 respostas HTTP 200. Cada coluna mostra a mediana de quatro rodadas, antes e depois. A CPU considera o processo da API. Os três últimos cenários servem de controle, pois não houve alteração em suas rotas.

| Consulta | Req/s antes | Req/s depois | p95 em ms | CPU em s/1.000 |
|---|---:|---:|---:|---:|
| Catálogo | 2.250 | 3.237 | 6,16 → 4,41 | 1,134 → 0,643 |
| Produto por ID | 2.550 | 2.594 | 5,46 → 5,22 | 0,955 → 0,930 |
| Categorias | 2.312 | 2.417 | 6,05 → 5,74 | 1,052 → 1,022 |
| Caixas | 2.409 | 2.582 | 5,94 → 5,44 | 0,977 → 0,959 |

O catálogo ganhou vazão em três dos quatro pares. A mediana subiu 43,8% e a CPU por mil respostas caiu 43,3%. A variação nos controles impede atribuir suas pequenas diferenças às mudanças.

## Verificação de acesso

Após as vendas, fizemos mais 500 chamadas sequenciais por rota e versão com gzip após 20 de aquecimento. O [perfil](profile.txt) mostra versão, rota, bytes comprimidos e média HTTP em ms. As linhas seguintes mostram chamadas, tempo total de execução SQL em ms e o prefixo da consulta.

| Rota atual | HTTP médio em ms | SQL de acesso em ms/chamada | Demais SQL em ms/chamada |
|---|---:|---:|---:|
| Catálogo | 0,842 | 0,084 | 0,000 |
| Produto por ID | 1,333 | 0,092 | 0,053 |
| Categorias | 1,352 | 0,086 | 0,047 |
| Caixas | 1,259 | 0,087 | 0,028 |

A consulta de acesso consumiu mais tempo de execução no banco que as consultas de dados em cada controle. Ela respondeu por cerca de 6% a 7% da latência HTTP média desses controles. A medição SQL exclui o trânsito até o banco, a espera pela conexão e o processamento na API. Não isolamos o custo do JWT. Mantivemos a verificação por requisição para que revogações feitas por outra réplica tenham efeito imediato.

## Vendas

Entre as 200 vendas medidas por versão, o tempo médio de planejamento e execução das instruções de criação e bloqueio do saldo caiu de 0,615 ms para 0,088 ms por venda. O saldo já existente exigiu uma instrução em vez de duas. A atualização posterior do saldo foi mantida e está fora desse cálculo.

| Métrica | Antes | Depois |
|---|---:|---:|
| Vendas/s pelo tempo acumulado | 34,51 | 37,08 |
| p50 em ms | 28,19 | 26,45 |
| p95 em ms | 38,57 | 37,82 |

A mediana melhorou em três dos quatro pares. O ganho total inclui a variação da máquina. O caixa terminou com 540 vendas e R$ 10.800,00, incluindo a preparação e o aquecimento.

## Método

Os dois executáveis .NET 11 Native AOT Linux x64 usaram o mesmo PostgreSQL 18.7 descartável com planejamento registrado em `pg_stat_statements`. A base seguiu a [preparação do comparativo com Go](../../README-go-vs-core-2026-12-24.md#como-reproduzir-a-carga). Os dois processos compartilharam uma empresa, o caixa e as chaves de teste. Jobs desligados, e-mail simulado e armazenamento em memória.

- Executamos quatro pares com o [load2](../../load2/main.go) e as opções `-c 8 -time 2s -endpoints reports,product,categories,cash`. A versão anterior recebeu carga primeiro nas rodadas 1 e 3. A nova começou nas rodadas 2 e 4. Conferimos a igualdade do JSON do catálogo do proprietário antes de aplicar carga.
- Em cada um dos oito lotes de vendas, um cliente sequencial fez cinco vendas de aquecimento e 50 medidas, sempre duas unidades do mesmo produto por pedido, alternando entre 100 produtos. Conferimos status, ID único, pagamento e caixa. Em `sales.jsonl`, o campo `stock` traz chamadas, planos, tempo total de planejamento e de execução em ms e o início do SQL de cada instrução que menciona `stock_balance`.
- Os números descrevem esta carga local. As janelas curtas são sensíveis à atividade da máquina. As vendas usam saldos já existentes, sem concorrência. Os testes funcionais cobrem a criação concorrente, o bloqueio de um saldo e pedidos com vários produtos.

[Consultas anteriores](before.jsonl) · [Consultas novas](after.jsonl) · [Vendas](sales.jsonl)

SHA-256 dos executáveis

- Antes `dbf76763b96053aa742138687f4e41ae5e3c95efc28764e1e105f8028604cd5f`
- Depois `6ab2e0772ec72d70a7004bac45b11b5bd7af7d237d2901228b78668bd5c8204b`

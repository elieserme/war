# Custo da auditoria do Core em 24/12/2026

O [ensaio de gravação da primeira revisão](revision/README.md) compara a implementação anterior com NpgsqlBatch e CTE.

Medições locais do Core a partir de `b69fdd3d` em Linux x64, .NET 11 Release JIT e PostgreSQL 18.7. Os ensaios usam bancos descartáveis. As alterações experimentais de gatilhos e chaves estrangeiras ficam restritas aos bancos criados pelo executor.

## O que preservar

- A [função de auditoria](../../core/src/Decisao.Core.Api/Migrations/0001_InitialCore.sql#L15) registra a mutação de cada linha em `audit_logs`, incluindo escritas SQL diretas, autor, ação e estados anterior e posterior filtrados. A função cobre 77 tabelas. Há também gravações fiscais explícitas.
- A [sessão de escrita](../../core/src/Decisao.Core.Api/Infrastructure/Data/DbWriteTx.cs#L74) cria uma revisão sob demanda e agrupa o estado da entidade por empresa e revisão. O [CRUD](../../core/src/Decisao.Core.Api/Infrastructure/Data/GenericCrudEngine.cs#L949) inclui os filhos no snapshot. Duas mudanças da mesma entidade na mesma revisão podem resultar em um único registro. O log por linha tem outra granularidade.
- A [sincronização de exclusões](../../core/src/Decisao.Core.Api/Features/Sync/SyncEndpoints.cs#L459) usa o número da revisão como cursor. A lixeira e o histórico usam os snapshots para verificar visibilidade e montar a resposta. Uma restauração lógica aparece como `restore` no log e criação no fluxo de revisões. Preservar o tratamento de revisões antigas com exclusão física.

## Reprodução

Use um ambiente de desenvolvimento isolado com SDK .NET 11, Python 3.11 ou superior, Podman ou Docker, cliente PostgreSQL 18, OpenSSL e curl. Reserve as portas locais 18421 a 18427. Execute a partir da raiz.

```sh
dotnet build core/Decisao.Core.slnx -c Release
bash bench/audit/run.sh sales > /tmp/core-sales.jsonl
bash bench/audit/run.sh trash > /tmp/core-trash.jsonl
```

O [executor](run.sh) usa Podman por padrão. Para Docker, exporte `CONTAINER_ENGINE=docker`. Ele sobe um PostgreSQL temporário com porta aleatória no loopback e inicia a API com DbUp e contas separadas. Desliga jobs, consultas externas e autovacuum e usa e-mail simulado e armazenamento em memória. Cada execução encerra suas instâncias. O ensaio não mede produção, concorrência ou o custo de manutenção de longo prazo.

## Vendas

O [cliente](measure.py) reutiliza a [carga de vendas](../sales/run.py). São três processos da mesma API, cada um com seu banco no mesmo servidor. Um operador por banco conclui vendas à vista. Para cada tamanho, cinco vendas de aquecimento por banco e 30 medidas, alternando as seis ordens possíveis cinco vezes. Tempos HTTP incluem a leitura da resposta. P50 é a mediana e p95 é a 29ª amostra ordenada. Consulte as [amostras e verificações](sales.jsonl).

- `baseline` usa o esquema do Core.
- `composite` remove somente `fk_audit_logs_company`. Mantém a FK composta de tenant e empresa, o controle de escopo, a imutabilidade e os campos auditados. As duas chaves de empresa são obrigatórias e o UUID da empresa é único. A experiência não se estende às FKs de revisão com exclusão em cascata.
- `diagnostic` desativa apenas os triggers que chamam `core_audit_write` no banco sintético. Mantém as revisões e as demais regras. Serve para estimar o custo do log por linha. A perda de rastreabilidade inviabiliza essa configuração operacionalmente.

O campo `wal_bytes` mede a diferença de WAL gerado pelos comandos de primeiro nível da conta da API via `pg_stat_statements`. Inclui o trabalho dos gatilhos. Os campos `log_bytes` e `revision_bytes` medem crescimento alocado via `pg_total_relation_size`, incluindo índices e TOAST. Os deltas por venda dependem da ocupação das páginas. O campo `exec_ms` soma tempo SQL do servidor. Os contadores incluem eventuais consultas auxiliares da conta durante a janela. A comparação entre variantes é descritiva, com uma rodada por cenário.

| Itens | Atual p50 / p95 (ms) | FK composta p50 / p95 (ms) | Diagnóstico p50 / p95 (ms) | Eventos por venda | WAL atual / diagnóstico (KiB) |
|---:|---:|---:|---:|---:|---:|
| 1 | 38,4 / 45,3 | 33,5 / 44,1 | 31,6 / 42,1 | 15 | 41,9 / 17,6 |
| 10 | 55,3 / 73,0 | 53,7 / 75,5 | 46,1 / 67,8 | 42 | 100,0 / 37,7 |
| 100 | 295,4 / 408,5 | 270,1 / 306,4 | 220,5 / 292,4 | 312 | 697,0 / 253,4 |
| 500 | 1.372,3 / 1.668,2 | 1.272,4 / 1.482,2 | 993,5 / 1.422,5 | 1.512 | 3.374,5 / 1.245,5 |

Cada variante completou 140 vendas contando aquecimento, total de R$ 213.850 e custo de R$ 85.540. As [verificações](../sales/verify.sql) encontraram 21.385 itens e movimentos por banco sem divergências nos custos auditados nem nos saldos. O cliente conferiu caixa e painel. Os dez grupos mais frequentes de eventos coincidiram entre a base e a FK composta. Isso não prova equivalência de todas as regras de integridade.

Em cada venda houve uma revisão com um registro agregado. O log por linha cresceu em três eventos por item (item de venda, movimento e saldo) mais 12 fixos. Em 500 itens, o crescimento médio de `audit_logs` foi de 1,91 MiB por pedido, contra 36,8 KiB nas revisões. Retirar os gatilhos no diagnóstico reduziu o WAL em 63,1% e a mediana em 27,6%. Esse resultado inclui a perda da auditoria por linha. Não é uma previsão de ganho de uma implementação que preserve os eventos.

A remoção da FK simples reduziu a mediana em 7,3% com 500 itens na rodada final e praticamente não mudou o WAL. Em uma execução preliminar, a mesma variante ficou 0,4% mais lenta nesse tamanho. O executor preliminar terminou com erro de shell após a coleta, pois o arquivo foi editado durante a execução. A tabela usa apenas a repetição concluída com sucesso. Antes de propor uma migração, repetir em várias rodadas com alternância de bancos, múltiplos caixas e testes de referências inválidas entre tenants.

## Lixeira

A consulta anterior do CRUD em `b69fdd3d` calcula a última revisão de cada entidade com `DISTINCT ON` e depois seleciona as exclusões. A [alternativa testada](trash.sql) começa por `rev_type = 2` e usa `NOT EXISTS` para descartar qualquer exclusão com revisão posterior do mesmo tenant, empresa, tipo e ID. Ela pode usar os índices existentes `ix_audit_record_trash` e `ix_audit_record_entity`. A ordenação final continua por revisão e ID decrescentes.

O ensaio copia a estrutura e os índices das duas tabelas para tabelas temporárias. Uma empresa, 10 mil produtos, cinco revisões por produto. Metade dos produtos excluídos volta na última revisão. Para cada distribuição, verificamos a contagem esperada e a igualdade das linhas com `EXCEPT ALL` nas duas direções. São duas execuções de aquecimento e 12 medidas por variante em ordem alternada. Usamos `EXPLAIN ANALYZE` com `TIMING OFF`. Os [tempos](trash.jsonl) são do executor SQL com identificadores de escopo constantes, sem rede, serialização ou filtragem de permissões na API.

| Produtos na lixeira | Mediana anterior | Mediana alternativa | Redução |
|---:|---:|---:|---:|
| 50 (0,5%) | 88,90 ms | 1,01 ms | 98,9% |
| 500 (5%) | 93,18 ms | 27,58 ms | 70,4% |
| 2.500 (25%) | 95,07 ms | 41,77 ms | 56,1% |

## Validação HTTP da lixeira

O [cliente HTTP](trash_http.py) compara o Core `b69fdd3d` e a versão otimizada em duas portas no mesmo PostgreSQL descartável, com autenticação, autorização e paginação reais. O cliente insere 50 mil revisões sintéticas de 10 mil marcas, com 500 exclusões vigentes e outras 500 já restauradas. A conta da empresa tem acesso a todas as marcas. A suíte do Core cobre separadamente vendedores com visibilidade restrita e isolamento entre empresas.

Execute após compilar a solução atual. Passe como segundo argumento o diretório da API anterior compilada com o mesmo SDK. A partir da raiz, use um diretório temporário.

```sh
base=$(mktemp -d)
git archive b69fdd3d core | tar -x -C "$base"
(cd "$base/core" && dotnet build src/Decisao.Core.Api -c Release)
bash bench/audit/run.sh trash-http "$base/core/src/Decisao.Core.Api/bin/Release/net11.0"
```

Para cada página de `GET /v1/brands/trash?size=20`, quatro aquecimentos e 20 leituras por versão com ordem alternada. Todas as respostas tiveram corpo idêntico em bytes, `X-Total-Count` igual a 500 e o mesmo `Link` após normalizar a porta. A tabela usa a [rodada isolada](trash-http.jsonl), sem compilação nem suíte concorrente.

| Página | Anterior p50 / p95 (ms) | Otimizada p50 / p95 (ms) | Redução da mediana |
|---|---:|---:|---:|
| 0, primeira | 80,86 / 99,82 | 54,95 / 67,93 | 32,0% |
| 24, última | 83,14 / 130,85 | 60,75 / 96,87 | 26,9% |
| 25, vazia | 84,45 / 115,39 | 68,95 / 101,35 | 18,4% |

Os ensaios SQL e HTTP usam dados e métodos diferentes. As porcentagens não são diretamente comparáveis. Esta rodada mede uma empresa e um cliente local.

## Auditoria de movimentos em lote

O [novo gatilho](../../core/src/Decisao.Core.Api/Migrations/0002_StockMovementAudit.sql) usa a tabela de transição do PostgreSQL para gravar todos os eventos de uma inserção de movimentos em uma única instrução. Até dez movimentos, o [Core](../../core/src/Decisao.Core.Api/Features/Stock/StockMovementBatch.cs) envia comandos individuais via NpgsqlBatch. Acima disso, utiliza uma instrução com `unnest`. Em ambos os caminhos o gatilho mantém um evento por movimento. A auditoria de atualizações de saldo continua por linha para preservar cada par de estados anterior e posterior.

Para comparar, compile o Core atual e execute os comandos abaixo. O executor inicia a mesma API em dois bancos com DbUp e reinstala o gatilho anterior apenas na base de referência. O cenário `sales` também restaura o gatilho original nas três bases para isolar o ensaio anterior.

```sh
bash bench/audit/run.sh batch > /tmp/core-batch.jsonl
REVERSE_BATCH=1 bash bench/audit/run.sh batch > /tmp/core-batch-reverse.jsonl
```

A [primeira rodada](batch.jsonl) e a [segunda](batch-reverse.jsonl) invertem a ordem de criação das bases, portas e primeira chamada. São cinco aquecimentos e 30 vendas medidas por tamanho e variante em cada rodada, alternando AB e BA. `movement_ms` mede o tempo médio por venda de todas as instruções de inserção em `stock_movement` segundo `pg_stat_statements`, incluindo gatilhos e verificações. A mediana HTTP mede a venda inteira. Cada par apresenta o tempo anterior e o novo em milissegundos.

| Itens | Inserções 1ª | Inserções 2ª | HTTP p50 1ª | HTTP p50 2ª |
|---:|---:|---:|---:|---:|
| 1 | 2,62 → 2,91 | 1,74 → 1,57 | 48,51 → 57,28 | 33,66 → 33,64 |
| 10 | 23,30 → 22,65 | 12,72 → 12,30 | 107,00 → 99,70 | 63,91 → 61,29 |
| 100 | 130,90 → 120,58 | 82,08 → 73,12 | 388,74 → 359,53 | 265,83 → 252,56 |
| 500 | 551,96 → 496,11 | 383,41 → 341,86 | 1.638,68 → 1.559,33 | 1.100,43 → 1.075,88 |

Nos lotes de 100 e 500, as inserções levaram de 7,9% a 10,9% menos tempo. O p95 HTTP de 500 itens piorou 6,2% na primeira rodada e melhorou 8,6% na segunda. Com um item a mediana piorou 18,1% na primeira e ficou estável na segunda. A variação do WAL por venda foi inferior a 0,1%. O ensaio tem um cliente e não comprova redução de latência sob concorrência.

Cada variante em cada rodada teve 140 vendas, 21.385 movimentos de venda e exatamente um evento de criação por movimento, com autor e snapshot conferidos contra a linha persistida. Valores de caixa, custo, estoque e revisões coincidiram. Os [testes de vendas](../../core/tests/Decisao.Core.Api.Tests/Features/SaleBatchTests.cs) cobrem repetição offline e os [testes de auditoria](../../core/tests/Decisao.Core.Api.Tests/Features/RowAuditTests.cs) verificam conflitos ignorados e rollback.

## Prioridades

1. A [lixeira do CRUD](../../core/src/Decisao.Core.Api/Infrastructure/Data/GenericCrudEngine.cs#L498) agora usa a consulta alternativa. A API percorre os snapshots candidatos para verificar permissões, inclusive as regras específicas por vendedor e estabelecimento. Conta todos os visíveis para `X-Total-Count`, mas só monta os objetos de resposta da página solicitada. O custo da leitura e interpretação dos snapshots ainda cresce com o número de exclusões vigentes. Aplicar `LIMIT` antes de conferir acesso pode produzir páginas incorretas.
2. Validar a auditoria de estoque com múltiplos caixas e medir novamente vendas pequenas e p95 antes de estender o gatilho a outras tabelas.
3. A [comparação de compressão e diferenças](compression.md) recomenda manter os snapshots integrais com a configuração atual do PostgreSQL. A retenção de revisões precisa respeitar a última exclusão restaurável e os cursores offline. Nenhuma limpeza, alteração de retenção, particionamento ou migração faz parte deste ensaio.

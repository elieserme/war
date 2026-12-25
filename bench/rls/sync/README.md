# Diagnóstico da primeira página de sincronização

O ensaio mede `GET /v1/sync/changes?limit=100` com RLS ativo em centros de custo e perguntas de ordens de serviço. O [patch de medição](trace.patch) é aplicado em uma cópia temporária do Core. O executável instrumentado retorna tempos em cabeçalho e é exclusivo do ensaio local. O código da API publicada permanece inalterado.

A [comparação com lotes e escritas concorrentes](batch/README.md) complementa este diagnóstico.

## Método

- Dois bancos PostgreSQL 18 descartáveis por série, uma API de referência e outra instrumentada, ambas Native AOT Linux x64 com pool de 20 conexões. A [carga sintética](../catalog/load/measure.mjs) usa 32 tenants distintos com uma empresa e um proprietário cada. Cada empresa tem 2.000 centros de custo e 2.000 perguntas. O perfil é desktop, sem dispositivo e sem cursor inicial.
- O [cliente](measure.mjs) compara os corpos HTTP com o binário original e verifica a continuação pelo cursor fora do cronômetro. As respostas da segunda página devem trazer 100 perguntas da empresa, sem repetir IDs da primeira.
- Na carga exclusiva, cada bloco aquece com 128 chamadas e mede 192 sincronizações. Na carga mista, o aquecimento tem 640 chamadas e a medição tem 960, com 192 sincronizações e quatro rotas de cadastro igualmente frequentes. Os tempos HTTP registrados são apenas os da sincronização. Há 1, 8 e 32 clientes simultâneos.
- Cada série registra 13.824 chamadas HTTP, incluindo 4.608 sincronizações. A primeira execução começa com os índices originais e cria um índice experimental de paginação. A segunda inverte a ordem dos índices e das concorrências. O índice usa `(tenant_id, company_uuid, updated_at, id)` em `service_order_question` com predicado `deleted_at is null and updated_at is not null`. Ele só existe nos bancos do ensaio.
- Os contadores de `pg_stat_statements` são zerados após o aquecimento. Cada grupo SQL contém chamadas, planejamentos, milissegundos de planejamento, milissegundos de execução e linhas. A segunda série acrescenta blocos compartilhados lidos ou encontrados em cache. A carga exclusiva permite contar instruções por página. A mista inclui as outras rotas e permite isolar a consulta de posições das perguntas pelo texto. Os planos resumidos vêm de `EXPLAIN ANALYZE` com a conta operacional, o contexto local e limites de 101 na série exploratória e 77 na segunda série. A consulta de diagnóstico representa a primeira página de perguntas isolada, com constantes. No feed real, após 24 registros de outros cadastros, o limite é 77 para retornar 76 perguntas e detectar que há mais resultados.
- A série exploratória em [fresh](fresh/) começa após a carga e análise das tabelas, sem controlar quando a manutenção automática ocorre. A série principal executa `VACUUM (ANALYZE)` nas perguntas antes de comparar os dois cenários, para testar leituras em uma tabela estável. A mesma API continua aplicando o contexto transacional e os filtros explícitos.
- A aquisição soma as duas chamadas a `OpenConnectionAsync` na autorização e na leitura. Inclui agendamento e eventual abertura física, além da espera pelo pool. A paginação inclui as consultas de posições e o consumo dos leitores. A apresentação inclui a leitura dos registros e seus filhos. A projeção de recursos, a montagem dos itens de alteração e a conversão final em JSON são medidas separadamente. O tempo HTTP inclui transporte local e descompressão. Os tempos do PostgreSQL já estão dentro dos tempos da API.

## Reprodução

Na raiz do repositório, use `python3 bench/rls/sync/summary.py` para conferir a série principal e `python3 bench/rls/sync/summary.py bench/rls/sync/fresh` para a exploratória. Para uma nova execução com .NET 11, Podman, Node e PostgreSQL, defina `api` com o caminho absoluto do executável original da D62.

```sh
set -e
work=$(mktemp -d)
bash bench/rls/timing/build.sh "$work/trace" sync
export SYNC_FRESH=0  # use 1 para a série exploratória
for i in 0 1; do
    CATALOG_REVERSE="$i" BENCH_CONTROL=sync-profile bash bench/access/saturation/run.sh \
        "$api" "$work/trace/out/Decisao.Core.Api" shared > "$work/run-$i.jsonl"
done
python3 bench/rls/sync/summary.py "$work"
```

## Resultados de 25/12/2026

As duas séries somaram 27.648 chamadas medidas, incluindo 9.216 primeiras páginas. As respostas conferiram com o binário original. Os controles de continuação por cursor também passaram. Cada linha da comparação usa 384 páginas por condição. Os números abaixo são da série principal, com tabela estabilizada.

| Carga | Clientes | p50 original (ms) | p50 com índice (ms) | p95 original (ms) | p95 com índice (ms) |
|---|---:|---:|---:|---:|---:|
| Exclusiva | 1 | 10,22 | 7,56 | 15,25 | 11,16 |
| Exclusiva | 8 | 29,70 | 23,82 | 43,95 | 38,07 |
| Exclusiva | 32 | 106,82 | 90,10 | 154,65 | 149,40 |
| Mista | 1 | 9,96 | 7,07 | 19,68 | 10,86 |
| Mista | 8 | 32,31 | 32,63 | 51,71 | 67,62 |
| Mista | 32 | 104,20 | 91,54 | 149,23 | 141,14 |

### Custo médio por página com 32 clientes

Tempos em milissegundos. A autorização exclui a aquisição de conexão. A leitura de registros exclui a projeção. A linha de paginação inclui a consulta das perguntas. O total do endpoint também inclui transação, cursor e outras operações menores.

| Etapa | Exclusiva original | Exclusiva com índice | Mista original | Mista com índice |
|---|---:|---:|---:|---:|
| Aquisição de conexões | 32,37 | 24,33 | 11,47 | 7,07 |
| Autorização e preparação | 5,40 | 5,74 | 6,50 | 6,06 |
| Verificação de histórico e contexto | 3,61 | 3,50 | 4,50 | 4,08 |
| Paginação de entidades | 33,71 | 23,68 | 39,83 | 26,04 |
| Leitura de registros | 22,24 | 21,97 | 26,13 | 26,65 |
| Projeção de recursos | 0,80 | 1,29 | 0,73 | 0,79 |
| Montagem de alterações | 0,43 | 0,84 | 0,46 | 0,48 |
| Conversão final em JSON | 0,75 | 0,83 | 0,87 | 0,81 |
| Total do endpoint | 102,15 | 84,72 | 93,81 | 75,16 |

Na carga exclusiva o PostgreSQL contou 19 instruções por página. São uma de autorização, uma de contexto e histórico, nove de posições, seis de dados e duas de controle da transação. Isso não equivale necessariamente a 19 viagens de rede. Com um ou oito clientes, a aquisição média ficou abaixo de 0,04 ms. Com 32, o pool de 20 passa a ser relevante. Na carga exclusiva, seu p95 de aquisição passou de 52,99 para 57,48 ms mesmo com a média menor.

### Efeito do índice

Nos dois bancos estabilizados, o plano original buscou 2.000 linhas, ordenou e retornou 77. O novo plano fez um `Index Only Scan` de 77 linhas. O diagnóstico passou de 1.173 para 4 acessos a blocos compartilhados. Na consulta real, a média passou de 1.167 para 4,8. Com 32 clientes exclusivos, o tempo médio de execução SQL das posições de perguntas passou de 9,136 para 0,283 ms. A consulta seguinte, que lê as perguntas, passou de 4,091 para 4,009 ms.

Na série exploratória, o plano capturado após a carga ainda escolheu a ordenação mesmo com o índice disponível. O p95 exclusivo com 32 clientes subiu de 145,87 para 252,27 ms. A série principal também teve variação entre bancos. Em carga exclusiva com 32 clientes o p95 caiu de 173,55 para 113,48 ms em um e subiu de 128,20 para 152,95 ms no outro. As séries foram executadas em horários diferentes e os planos de diagnóstico usaram limites distintos. Não é possível atribuir a diferença entre as séries somente à manutenção da tabela.

**Decisão.** Priorizar o índice de paginação para validação com gravações concorrentes, estatísticas representativas e medição do custo de escrita antes de propor uma migração. A segunda hipótese é reduzir consultas sequenciais de posições, preservando a ordem das entidades, os filtros de loja e o avanço dos cursores. Manter o pool de 20 e a serialização atual até medir essas alternativas. O ensaio não alterou o esquema da API nem habilitou políticas em produção.

# Piloto de RLS em cores

A [D62](catalog/README.md) ampliou o escopo em bancos descartáveis. Os resultados originais desta página antecedem a D61. O [ensaio com Dapper.AOT](dapper/README.md) compara os dois binários com a política ativa. Os patches de instrumentação e de detalhe foram adaptados ao código atual para novas medições.


Em 24/12/2026, o piloto da [D60](../../docs/architecture/DECISIONS.md) corrigiu a leitura após criação em `/v1/colors`. Com a política ativa, a API anterior ainda devolveu 404 ao próprio usuário. A nova devolveu 200 e manteve 404 para a outra empresa. A ativação ocorreu apenas em bancos descartáveis. Recomendamos manter o escopo em cores até repetir as medições em homologação com dados representativos.

## Validação

- Os 368 testes da API passaram no PostgreSQL 18.7 com RLS ativa em cores. Os [testes de isolamento](../../core/tests/Decisao.Core.Api.Tests/Features/CatalogScopeTests.cs) verificam tabela e view com a conta da aplicação, falta de contexto, empresa irmã, leitura sem filtros, paginação, exportação, histórico e restauração. A matriz de rotas e 43 testes web de configurações e tabelas passaram. O contrato HTTP foi preservado.
- O [teste nativo](../../core/tests/native-smoke.sh) passou em Linux x64 com banco vazio e na atualização a partir de `a88d26e5`. A segunda execução do DbUp preservou o diário. A troca para uma empresa irmã ocultou os dados da empresa inicial.
- A [sonda](Program.cs) usou uma conexão física com `NoResetOnClose`, duas empresas no mesmo tenant e uma em outro. Após commit, rollback, erro SQL e cancelamento, a leitura sem escopo retornou zero linhas. No [ensaio da política instalada](scoped-1.jsonl), a mediana da consulta Npgsql com lote implícito foi 0,266 ms em 1.500 leituras. A consulta direta sem política teve mediana de 0,232 ms. Não há autenticação HTTP nesses tempos.
- O [teste HTTP](pilot.mjs) validou em cada banco 160 leituras próprias e 160 tentativas cruzadas, com oito clientes concorrentes. Ao final, a desativação restaurou a compatibilidade do executável anterior. Não houve implantação.

## Custo HTTP do primeiro piloto

Cada célula contém p50 / p95 em milissegundos. São 540 amostras por célula em três bancos descartáveis. Os corpos de resposta coincidiram byte a byte para cada consulta dentro de cada banco.

| GET de cores | Anterior sem RLS | Nova sem RLS | Nova com RLS |
| --- | ---: | ---: | ---: |
| Detalhe | 1,084 / 2,302 | 1,495 / 2,154 | 1,451 / 2,633 |
| Lista de uma linha | 1,374 / 2,399 | 1,600 / 2,333 | 1,569 / 2,532 |
| Contagem | 1,257 / 2,433 | 1,414 / 2,259 | 1,482 / 3,198 |

A mediana do detalhe aumentou 0,367 ms (33,9%) frente à versão anterior. A nova versão já apresentava custo adicional com a política desligada. Ela separa a autorização da leitura e envia o contexto no lote. O p95 da contagem com RLS subiu 0,765 ms frente à versão anterior. Os resultados não permitem atribuir toda a diferença ao PostgreSQL.

As rodadas [1](http-1.jsonl), [2](http-2.jsonl) e [3](http-3.jsonl) somam 4.860 requisições medidas. O cliente alternou a ordem dos três cenários em nove rodadas por banco. Cada operação usou três aquecimentos e 20 chamadas sequenciais cronometradas por bloco. Os testes concorrentes ficaram fora da medição. O catálogo tinha duas cores por empresa e o host era compartilhado. O [verificador](pilot.py) valida também o [inventário de escopos](SCOPE.md).

## Autorização e detalhe em uma ida ao banco

Mantivemos a autorização separada. O [experimento](detail.patch) substituiu as duas idas ao banco por um lote Npgsql. O primeiro comando verificava vínculo, sessão, usuário e permissão antes de definir o contexto local. O segundo filtrava a cor pelo escopo, pela empresa do token, pelo ID e pela exclusão lógica. A alteração ficou fora da API.

Em uma primeira tentativa, apenas a API candidata recebeu a carga concorrente de isolamento antes da medição. Como até as rotas inalteradas variaram, repetimos com 160 leituras próprias e 160 cruzadas por executável em cada banco. A tabela abaixo usa apenas a repetição equilibrada. Cada célula mostra p50 / p95 em ms de 540 requisições. Os três bancos [1](paired/http-1.jsonl), [2](paired/http-2.jsonl) e [3](paired/http-3.jsonl) usaram a mesma política no controle e na última coluna.

| GET de cores | Piloto com RLS | Lote sem RLS | Lote com RLS |
| --- | ---: | ---: | ---: |
| Detalhe | 1,793 / 3,291 | 2,029 / 4,636 | 1,910 / 4,357 |
| Lista de uma linha | 2,078 / 4,148 | 2,052 / 4,489 | 2,032 / 4,616 |
| Contagem | 1,776 / 3,505 | 1,804 / 3,256 | 1,804 / 4,358 |

Com RLS, o detalhe ficou 6,5% mais lento na mediana e 32,4% no p95. A variação do p95 também nas rotas inalteradas limita a interpretação. O lote aumentou a complexidade sem ganho demonstrado. A [medição local por etapa](timing/README.md) separa planejamento, execução e autorização. Falta medir a comunicação entre API e PostgreSQL em homologação.

Em outros três bancos [1](legacy/http-1.jsonl), [2](legacy/http-2.jsonl) e [3](legacy/http-3.jsonl), a mediana do detalhe foi 1,519 ms na versão anterior à política e 1,644 ms no lote com RLS. Compare apenas cenários dentro da mesma série, pois a carga no host variou. Os dois conjuntos equilibrados somam 9.720 chamadas medidas.

O [cliente](pilot.mjs) também usa `pg_stat_statements` fora da medição. Após revogar a sessão, a API mantida evita a consulta da cor e a candidata executa a consulta sem retornar linhas. O acesso cruzado não retorna linhas e o válido retorna uma, com a política ligada e desligada.

## Como funciona

A [migração 0004](../../core/src/Decisao.Core.Api/Migrations/0004_ColorScope.sql) cria uma política para todas as operações de `public.color`. A restrição só entra em vigor quando o administrador habilita RLS. A condição exige que `tenant_id` e `company_uuid` correspondam ao vínculo ativo. O [PostgreSQL](https://www.postgresql.org/docs/18/ddl-rowsecurity.html) usa `USING` para a visibilidade das linhas e `WITH CHECK` para validar os dados gravados. Contexto vazio ou ausente não concede acesso. O filtro de exclusão lógica permanece na aplicação e na view para permitir restauração.

O [cadastro de cores](../../core/src/Decisao.Core.Api/Features/Registers/Catalog/ColorsUnitsBrands.cs) autentica e autoriza o usuário antes de consultar os dados. A [sessão](../../core/src/Decisao.Core.Api/Infrastructure/Data/DbSession.cs) envia os dois identificadores de `ITenantContext` com [set_config local](https://www.postgresql.org/docs/18/functions-admin.html) e a leitura no mesmo [lote Npgsql](https://www.npgsql.org/doc/basic-usage.html#batching). A transação implícita termina com o lote. A [página](../../core/src/Decisao.Core.Api/Infrastructure/Data/FlatPageResult.cs) inclui contagem e dados juntos. A [leitura por ID](../../core/src/Decisao.Core.Api/Infrastructure/Data/GenericCrudEngine.cs) também cobre a releitura após criação, inclusão por PUT e restauração. As escritas continuam usando o contexto da transação explícita. A regra não se estende ao histórico de revisões, à lixeira ou às demais tabelas. Os filtros de acesso nesses fluxos continuam obrigatórios.

O papel de execução pode definir parâmetros personalizados. Essa proteção limita omissões acidentais de filtros quando o contexto está correto. Não comprova a identidade do solicitante nem protege contra execução arbitrária de SQL pelo papel de aplicação. Administradores, superusuários e papéis com `BYPASSRLS` exigem controles próprios. Tarefas globais e leituras com filhos ou consultas posteriores precisam de análise antes de receber a política.

## Ativação controlada em homologação

1. Publicar a versão compatível e confirmar o registro de `0004_ColorScope.sql` no diário DbUp. Drenar todas as instâncias antigas e identificar os consumidores SQL diretos. A versão anterior devolve 404 para o próprio detalhe quando a política está ativa.
2. Conferir o papel operacional e a definição da política. A conta da API deve ser distinta da de migração, sem privilégios de proprietário, superusuário ou bypass, inclusive por papéis herdados. Confirmar que não há políticas permissivas adicionais. Validar a leitura antes da mudança.
3. Em banco de homologação autorizado, usar o proprietário da tabela para a alteração abaixo. O bloqueio de DDL deve ser breve. Se houver timeout, fazer rollback e investigar antes de repetir.

```sql
BEGIN;
SET LOCAL lock_timeout = '3s';
ALTER TABLE public.color ENABLE ROW LEVEL SECURITY, FORCE ROW LEVEL SECURITY;
COMMIT;
```

4. Em nova conexão com a conta operacional, verificar que a consulta abaixo retorna verdadeiro. Repetir criação, leitura, paginação, exportação, alteração, exclusão, histórico e restauração em empresas distintas. Monitorar 404 inesperados, SQLSTATE 42501 e latência de detalhe e lista.

```sql
SELECT row_security_active('public.color');
```

5. Se os controles falharem, desativar a política antes de reintroduzir qualquer binário antigo. Preservar a política instalada, as chaves e os filtros explícitos. Confirmar acesso apenas aos dados autorizados pelas rotas da API.

```sql
BEGIN;
SET LOCAL lock_timeout = '3s';
ALTER TABLE public.color DISABLE ROW LEVEL SECURITY, NO FORCE ROW LEVEL SECURITY;
COMMIT;
```

## Reprodução local

Usar um ambiente isolado com PostgreSQL 18 via Podman, .NET 11, ferramentas Native AOT Linux x64, Node, Python, cliente PostgreSQL e os [pré-requisitos do executor](../access/saturation/README.md#reprodução). Os comandos sobem somente bancos descartáveis. O [cliente HTTP](pilot.mjs) cria dados sintéticos e alterna a configuração no banco de teste. A referência local medida foi a publicação do ensaio anterior de auditoria, com o contador de alocações sem uso. A API nova foi publicada sem instrumentação.

```bash
set -euo pipefail
work=$(mktemp -d)
mkdir "$work/base"
git archive a88d26e5 core | tar -xf - -C "$work/base"
build=$PWD/bench/mapper/print/build.sh
(cd "$work/base" && bash "$build" "$work/previous")
dotnet publish core/src/Decisao.Core.Api -c Release -r linux-x64 -o "$work/current"
dotnet build bench/rls -c Release
prev=$work/previous/out/Decisao.Core.Api
api=$work/current/Decisao.Core.Api
CONTAINER_ENGINE=podman bash core/tests/native-smoke.sh "$api" "$prev"
CONTAINER_ENGINE=podman bash core/tests/native-smoke.sh "$api"
BENCH_CONTROL=isolation bash bench/access/saturation/run.sh "$api" "$api" shared > "$work/scoped-1.jsonl"
for i in 1 2 3; do
    BENCH_CONTROL=color-pilot bash bench/access/saturation/run.sh "$prev" "$api" shared > "$work/http-$i.jsonl"
done
python3 bench/rls/summary.py --pilot "$work"
python3 bench/rls/pilot.py "$work"
```

### Reprodução da alternativa descartada

Use as variáveis do bloco anterior. Aplique a [alteração experimental](detail.patch) somente à cópia temporária. O segundo executável deve conter o lote quando `BATCH_DETAIL=1`. A opção `COMPARE_SCOPED=1` mantém a política ligada também no primeiro executável durante as medições desse cenário.

```bash
mkdir -p "$work/candidate" "$work/paired" "$work/legacy"
git ls-files -co --exclude-standard -z core | tar --null -T - -cf - | tar -xf - -C "$work/candidate"
patch -d "$work/candidate" -p1 < bench/rls/detail.patch
dotnet publish "$work/candidate/core/src/Decisao.Core.Api" -c Release -r linux-x64 -o "$work/batch"
for i in 1 2 3; do
    BATCH_DETAIL=1 COMPARE_SCOPED=1 BENCH_CONTROL=color-pilot bash bench/access/saturation/run.sh \
        "$api" "$work/batch/Decisao.Core.Api" shared > "$work/paired/http-$i.jsonl"
    BATCH_DETAIL=1 BENCH_CONTROL=color-pilot bash bench/access/saturation/run.sh \
        "$prev" "$work/batch/Decisao.Core.Api" shared > "$work/legacy/http-$i.jsonl"
done
python3 bench/rls/pilot.py "$work/paired"
python3 bench/rls/pilot.py "$work/legacy"
```

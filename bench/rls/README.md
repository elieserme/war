# RLS como segunda camada de isolamento no Core

A [D60](../../docs/architecture/DECISIONS.md) autorizou o [piloto de cores](PILOT.md) após a avaliação inicial. A [classificação de escopo](SCOPE.md) cobre as 85 tabelas com tenant e empresa e separa as demais 19. Os resultados abaixo descrevem o Core em `a88d26e5`, antes da adaptação. A reprodução usa uma cópia dessa revisão.

## Resultado funcional

Em três bancos PostgreSQL 18.7 descartáveis, o [teste HTTP](probe.mjs) aplicou uma política apenas a `public.color`. Usou duas empresas de um tenant e uma de outro. A política exige simultaneamente `tenant_id` e `company_uuid` no `USING` e no `WITH CHECK`. Configurações locais ausentes ou vazias não concedem acesso.

- Antes da política, o detalhe próprio retornou 200 e o detalhe de outro tenant retornou 404.
- Com a política, o próprio detalhe retornou 404. A criação retornou 201 e o banco confirmou a inserção, mas o GET seguinte retornou 404. O [CRUD](../../core/src/Decisao.Core.Api/Infrastructure/Data/GenericCrudEngine.cs) pode responder com o objeto de entrada quando a releitura após o commit não encontra a linha.
- Na [sonda Npgsql](Program.cs), uma leitura deliberadamente sem filtro por empresa só viu a linha da empresa vinculada. A empresa irmã ficou isolada. A tabela e a view negaram leitura sem contexto. Contexto parcial ou com tenant e empresa incompatíveis não mostrou linhas. A tentativa de inserir sem contexto falhou com SQLSTATE 42501. UPDATE e DELETE fora da empresa atingiram zero linhas.
- A mesma conexão física, com pool de tamanho um, foi reutilizada após commit, rollback e erro em lote implícito. O contexto local não persistiu nesses casos. A conexão administrativa proprietária continuou vendo as três empresas. O teste não cobre cancelamento, concorrência ou troca de pool por proxy.

## Custo da leitura

O ensaio mediu uma contagem pontual por nome em `active_color`, sempre com os filtros explícitos de tenant e empresa, com 2.000 linhas adicionais por empresa. As cinco variantes alternaram posição em 15 rodadas por banco. Cada bloco descartou dez aquecimentos e mediu cem requisições Npgsql sequenciais, alternando tenants. Foram 4.500 amostras por variante em host compartilhado. A última coluna usa a mediana das razões entre medianas de blocos correspondentes. Os tempos excluem autenticação, autorização e HTTP.

| Variante | p50 (ms) | p95 (ms) | Variação pareada |
| --- | ---: | ---: | ---: |
| Consulta direta sem RLS | 0,2753 | 0,8365 | referência |
| Transação explícita e contexto sem RLS | 0,7026 | 1,8444 | +156,3% |
| Transação explícita, contexto e RLS | 0,7103 | 1,8795 | +165,4% |
| RLS com contexto e leitura em lote, commit explícito | 0,5493 | 1,6642 | +93,7% |
| RLS com contexto e leitura em lote, transação implícita | 0,3276 | 0,9457 | +17,9% |

A diferença entre as duas variantes com contexto separado foi pequena frente ao custo de abrir e concluir a transação. Para uma leitura contida em um único lote, a [transação implícita do Npgsql](https://www.npgsql.org/doc/basic-usage.html#batching) foi a alternativa mais rápida com RLS. O contexto termina junto com o lote. Leituras com comandos posteriores, como paginação e carregamento de filhos, precisam de uma transação explícita ou de contexto em cada lote. Não extrapolar estes valores para relatórios, escrita ou vazão da API.

## Condições avaliadas antes do piloto

1. Registrar a decisão e atualizar as regras do Core antes de integrar a mudança. Preservar filtros parametrizados, FKs compostas, o gatilho de escopo, autorização por estabelecimento, exclusão lógica e auditoria. RLS deve limitar erros de escopo no SQL. Um papel capaz de executar SQL arbitrário também pode definir os parâmetros personalizados. Esses parâmetros não autenticam o usuário.
2. Definir o contexto pelo vínculo autenticado. Na [sessão](../../core/src/Decisao.Core.Api/Infrastructure/Data/DbSession.cs), a escrita com `ITenantContext` já valida o vínculo e usa [set_config local](https://www.postgresql.org/docs/18/functions-admin.html). A leitura por chave textual não faz essa vinculação. Há 90 ocorrências textuais de `.ReadAsync(caller.CompanyId` na API analisada. O [detalhe combinado](../../core/src/Decisao.Core.Api/Infrastructure/Data/AuthorizedDetail.cs) ainda resolve o acesso e busca o recurso na mesma instrução. O piloto deve validar o vínculo antes da consulta protegida e medir o custo dessa separação. Evitar estado de sessão com [No Reset On Close](https://www.npgsql.org/doc/connection-string-parameters.html).
3. Classificar o acesso tabela por tabela. O catálogo público da instalação de teste tinha 104 tabelas comuns, 85 com ambas as colunas e nenhuma com RLS ativa. As 41 views `active_*` tinham [security_invoker](https://www.postgresql.org/docs/18/sql-createview.html). A presença das colunas não determina a política. Separar cadastros de empresa, operações de grupo, autenticação, cobrança, plataforma, sincronização e jobs globais. As funções `core_company` e `core_tenant` consultam `company`. Evitar políticas recursivas ou que bloqueiem a própria resolução do vínculo.
4. Separar o proprietário de migração do papel de execução, sem superusuário, `BYPASSRLS` ou privilégios de proprietário na API. Avaliar `FORCE ROW LEVEL SECURITY` para proprietários sem bloquear manutenção. Revisar privilégios de funções e tarefas globais. O [PostgreSQL](https://www.postgresql.org/docs/18/ddl-rowsecurity.html) prevê exceções para proprietários e verificações de integridade. Não usar uma permissão ampla de contingência se o contexto faltar.
5. Em homologação, testar empresa irmã, troca e revogação do vínculo, 401/403/404, falhas, cancelamento, pool concorrente, sincronização offline, exclusão/restauração e auditoria. Verificar também como tratar UPDATE/DELETE que passam a afetar zero linhas em lugar do erro de escopo do gatilho. Publicar primeiro o código que propaga contexto, depois ativar a política por tabela. Ensaiar reversão da política mantendo os filtros explícitos antes de expandir.

## Reprodução

Use os [pré-requisitos do executor](../access/saturation/README.md#reprodução), SDK .NET 11, Npgsql 11 e uma publicação Linux x64 da API. O [executor](../access/saturation/run.sh) cria o contêiner descartável, usa DbUp, desliga integrações externas e remove o banco no fim. Execute na raiz com os scripts abaixo e apenas em ambiente local isolado. A sonda administrativa altera políticas da tabela de teste. A API utilizada na medição tinha o contador de alocações do [build temporário](../mapper/print/build.sh). O contador não foi consultado.

```bash
set -e
work=$(mktemp -d)
mkdir "$work/old"
git archive a88d26e5 core | tar -xf - -C "$work/old"
build=$PWD/bench/mapper/print/build.sh
(cd "$work/old" && bash "$build" "$work/api")
api=$work/api/out/Decisao.Core.Api
dotnet build bench/rls -c Release
for run in 1 2 3; do
    BENCH_CONTROL=isolation bash bench/access/saturation/run.sh "$api" "$api" shared > "$work/run-$run.jsonl"
done
python3 bench/rls/summary.py "$work"
```

O [verificador](summary.py) sem argumentos lê as três medições publicadas [1](run-1.jsonl), [2](run-2.jsonl) e [3](run-3.jsonl).

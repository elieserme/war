# RLS em centros de custo e perguntas de ordens de serviço

A [D62](../../../docs/architecture/DECISIONS.md) amplia o piloto de cores. A [migração 0005](../../../core/src/Decisao.Core.Api/Migrations/0005_CatalogScope.sql) instala as políticas sem habilitá-las. Ambas exigem o par de UUIDs de tenant e empresa nas linhas lidas e gravadas. O esquema já possui índices em `(tenant_id, company_uuid)` e views ativas com `security_invoker`. O cadastro continua exigindo autorização por rota e filtragem explícita.

| Tabela | Política | Fluxos a validar |
|---|---|---|
| `public.cost_center` | `cost_center_scope` | Cadastro, centro vinculado ao título financeiro e baixa |
| `public.service_order_question` | `service_order_question_scope` | Cadastro, abertura de ordem com resposta obrigatória, sincronização incremental, exclusão e restauração |

O [CRUD](../../../core/src/Decisao.Core.Api/Infrastructure/Data/GenericCrudEngine.cs) vincula o contexto no mesmo lote da leitura. As escritas usam a transação autenticada. Na [sincronização](../../../core/src/Decisao.Core.Api/Features/Sync/SyncCursor.cs), a validação do cursor também define as duas chaves locais no início de cada transação de leitura repetível. O cursor conserva o formato original. Centros de custo continuam fora do feed. O piloto cobre falhas acidentais de filtragem com contexto válido. A conta operacional pode alterar os parâmetros da própria sessão.

## Homologação e reversão

1. Verificar o diário DbUp, a versão de todas as instâncias e os consumidores SQL diretos. Conferir as condições do [procedimento de cores](../PILOT.md#ativação-controlada-em-homologação), inclusive privilégios da conta operacional e políticas adicionais.
2. Em homologação autorizada, aplicar o procedimento de cores separadamente com `public.cost_center` e depois `public.service_order_question` no lugar de `public.color`. Após cada ativação, verificar `row_security_active` com a conta da API em nova conexão. Repetir os [testes de isolamento](../../../core/tests/Decisao.Core.Api.Tests/Features/CatalogScopeTests.cs) em dados sintéticos, incluindo empresas irmãs, consulta sem contexto e exportação. Validar também os fluxos da tabela acima.
3. Comparar respostas, latência, erros, títulos e cursores com a política desligada. Verificar perguntas obrigatórias e exclusões no cliente offline. A versão anterior pode omitir dados sem apresentar erro HTTP.
4. Se necessário, usar a reversão do procedimento de cores na tabela afetada. Antes de voltar ao binário anterior à 0005, desativar as duas novas políticas, verificar a leitura e preservar os scripts aplicados. Nenhuma alteração na política de cores é necessária para voltar à versão imediatamente anterior.

## Benchmark local

O [ensaio](measure.mjs) usa dois binários Native AOT Linux x64, duas empresas sintéticas com um registro por cadastro e PostgreSQL 18 descartável. A referência é o executável local preservado após a otimização de lotes, sem a D62. As duas APIs usam Dapper.AOT e pools de 20 conexões. Cada banco alterna os cenários em nove ciclos medidos, com três leituras de aquecimento antes das dez amostras por rota e bloco. O cliente confere os corpos HTTP, intercala acessos de empresas distintas, verifica o feed e testa a referência novamente após desativar as políticas.

Para repetir na raiz do repositório com Podman, defina `before` e `after` com os caminhos dos dois executáveis.

```sh
out=$(mktemp -d)
for i in 1 2 3; do
    BENCH_CONTROL=catalog-scope bash bench/access/saturation/run.sh "$before" "$after" shared > "$out/http-$i.jsonl" || exit 1
done
python3 bench/rls/catalog/summary.py "$out"
```

## Resultado de 25/12/2026

**Limitação identificada posteriormente.** Apenas a API nova recebeu a carga concorrente inicial neste ensaio. Para decidir sobre desempenho, use o [diagnóstico com aquecimento equilibrado](profile/README.md). Mantivemos abaixo os dados originais para reprodução.

Três bancos descartáveis, 4.050 amostras, 270 por combinação de rota e cenário. A primeira coluna de tempos corresponde ao binário anterior. As outras duas usam a mesma versão nova. Cada célula contém p50 e p95 em milissegundos.

| Rota | Anterior | Políticas inativas | Políticas ativas |
|---|---:|---:|---:|
| Centros de custo, lista | 1,208 / 2,630 | 1,900 / 2,781 | 2,050 / 4,302 |
| Centros de custo, detalhe | 1,124 / 2,477 | 1,412 / 2,013 | 1,556 / 2,509 |
| Perguntas, lista | 1,245 / 3,338 | 1,943 / 2,604 | 2,071 / 4,421 |
| Perguntas, detalhe | 1,190 / 2,173 | 1,500 / 2,932 | 1,610 / 2,296 |
| Sincronização inicial | 5,847 / 9,307 | 6,939 / 11,862 | 6,996 / 10,685 |

A maior parte da diferença na mediana já aparece com a versão nova e as políticas inativas. O ensaio alterna o estado por DDL e inicia o binário anterior primeiro. Não isola custos de processo, replanejamento e execução SQL. A amostra usa cadastros pequenos e uma única página de sincronização. Antes de ativar em produção ou ampliar o piloto, medir a preparação do contexto e os planos de execução em homologação sob carga representativa. Conferir especialmente o p95 das listas.

Para recalcular a partir dos três arquivos, execute `python3 bench/rls/catalog/summary.py`.

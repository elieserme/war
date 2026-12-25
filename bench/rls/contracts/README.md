# Isolamento dos modelos de contrato em 25/12/2026

A [D63](../../../docs/architecture/DECISIONS.md) inclui `public.contract_template` no piloto de RLS. A [migração 0006](../../../core/src/Decisao.Core.Api/Migrations/0006_ContractTemplateScope.sql) instala a política `contract_template_scope` sem ativá-la. A tabela já tem índice em `(tenant_id, company_uuid)`, unicidade por empresa e tipo para modelos não excluídos e uma view ativa com `security_invoker`.

O [cadastro](../../../core/src/Decisao.Core.Api/Features/Contracts/ContractsEndpoints.cs) vincula o contexto no lote das leituras e na transação autenticada das escritas. A [impressão](../../../core/src/Decisao.Core.Api/Features/Contracts/PrintParties.cs) usa o mesmo mecanismo de leitura para vendas e ordens de serviço. O filtro explícito de tenant, empresa e tipo continua na consulta. O usuário autorizado a imprimir continua podendo receber o texto preenchido sem permissão de administrar os modelos. O cadastro está fora da sincronização offline.

A política restringe leitura e escrita ao par de UUIDs autenticados. Contexto ausente ou incompleto impede acesso. A conta de aplicação deve ser diferente da conta de migração, sem superusuário, propriedade da tabela ou `BYPASSRLS`. Essa camada protege contra omissões de filtros. A própria conexão pode alterar os parâmetros de sessão.

## Homologação e reversão

Antes de habilitar, confirme o diário do DbUp, a política instalada e todas as instâncias atualizadas. Uma instância antiga pode imprimir o contrato padrão silenciosamente se o modelo personalizado ficar invisível. Registre uma impressão de referência de cada tipo antes de ativar.

```sql
SELECT p.polname, c.relrowsecurity, c.relforcerowsecurity
FROM pg_policy p
JOIN pg_class c ON c.oid = p.polrelid
WHERE c.oid = 'public.contract_template'::regclass
  AND p.polname = 'contract_template_scope';
```

Para homologar em ambiente dedicado, execute com o proprietário da tabela.

```sql
ALTER TABLE public.contract_template ENABLE ROW LEVEL SECURITY, FORCE ROW LEVEL SECURITY;
```

Compare o conteúdo personalizado das duas impressões. Confira a empresa irmã, um tenant distinto, exclusão, volta ao padrão, restauração e permissões. Use a conta de aplicação para confirmar que uma consulta sem contexto não retorna linhas. Em caso de divergência, reverta a ativação antes de voltar a uma versão antiga e repita a conferência.

```sql
ALTER TABLE public.contract_template DISABLE ROW LEVEL SECURITY, NO FORCE ROW LEVEL SECURITY;
```

## Ensaio local

O [cliente](measure.mjs) compara o executável anterior com a política desligada, o atual com a política desligada e o atual com a política ligada. Cada execução usa duas empresas em um PostgreSQL 18 descartável. O cliente alterna as empresas em 32 tarefas concorrentes por versão, compara a lista com o modelo próprio, exige 404 para o modelo alheio e valida o texto personalizado da ordem de serviço. Ao final desliga a política e verifica a compatibilidade do executável anterior.

Após o aquecimento concorrente e uma rodada descartada, cada rota tem nove rodadas em ordem alternada, três chamadas de aquecimento e dez medições sequenciais por bloco. O corpo completo da lista e do detalhe deve coincidir com a referência. Na impressão comparamos o objeto de contrato. A duração inclui a leitura e descompressão da resposta. O ensaio mede um modelo por empresa e não estima a capacidade de produção. As trocas de estado por DDL podem afetar os planos do PostgreSQL.

Foram 2.430 leituras medidas em três bancos, 270 por célula. Cada célula mostra p50 / p95 em ms. As 96 tentativas concorrentes de leitura cruzada com a política ativa receberam 404, fora das janelas medidas.

| Rota | Anterior | Atual com política inativa | Atual com política ativa |
|---|---:|---:|---:|
| Lista | 2,197 / 4,713 | 2,168 / 3,689 | 2,356 / 3,808 |
| Detalhe | 1,627 / 2,805 | 1,623 / 2,831 | 1,866 / 2,994 |
| Impressão de OS | 3,892 / 9,827 | 3,623 / 9,781 | 3,757 / 8,555 |

No mesmo binário, ativar a política elevou a mediana da lista em 0,188 ms, do detalhe em 0,243 ms e da impressão em 0,134 ms. O p95 da impressão oscilou para baixo. Repetir a medição em homologação antes de estimar o impacto em produção.

A suíte da API passou nos 379 testes com as quatro políticas habilitadas. Os [testes de escopo](../../../core/tests/Decisao.Core.Api.Tests/Features/CatalogScopeTests.cs) cobrem também a view, contexto incompleto, escrita sem contexto, tentativa de atualizar uma empresa irmã e restauração. A impressão personalizada foi validada em [vendas](../../../core/tests/Decisao.Core.Api.Tests/Features/SalesTests.cs) e [ordens de serviço](../../../core/tests/Decisao.Core.Api.Tests/Features/ServiceOrderTests.cs). O [teste nativo](../../../core/tests/native-smoke.sh) passou em banco vazio, reinicialização sem novos scripts e atualização com a migração 0006. A publicação Linux x64 emitiu o aviso IL2104 de Dapper.AOT.

## Reprodução

O [gerador](../../access/saturation/README.md#reprodução) usa dois executáveis Native AOT no mesmo banco descartável. Na raiz do projeto, defina `before` e `after` com os caminhos absolutos do Core anterior e do atual. Os arquivos [1](http-1.jsonl), [2](http-2.jsonl) e [3](http-3.jsonl) podem ser validados com `python3 -B bench/rls/catalog/summary.py bench/rls/contracts`.

```bash
out=$(mktemp -d)
mkdir "$out/contracts"
for i in 1 2 3; do
    BENCH_CONTROL=contract-scope bash bench/access/saturation/run.sh "$before" "$after" shared > "$out/contracts/http-$i.jsonl"
done
python3 -B bench/rls/catalog/summary.py "$out/contracts"
```

| Binário | SHA-256 |
|---|---|
| Anterior | `d5f4505842abb35a9a5f310a8b5dd5e06c9e8fcf6a39099bf99ae65dbbf7ef8d` |
| Atual | `386b09184b5d454e44c3b909c69958b643a70744c16411faae303b401ce89297` |

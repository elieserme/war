# RLS em marcas e modelos em 25/12/2026

A [D64](../../../docs/architecture/DECISIONS.md) inclui `public.brand` e `public.brand_model` no piloto. A [migração 0007](../../../core/src/Decisao.Core.Api/Migrations/0007_BrandScope.sql) cria as políticas sem ativá-las. Os índices por tenant e empresa, a chave estrangeira composta por empresa e marca e as views ativas com `security_invoker` já existem no [esquema inicial](../../../core/src/Decisao.Core.Api/Migrations/0001_InitialCore.sql).

## Escopo das leituras

- No [detalhe](../../../core/src/Decisao.Core.Api/Infrastructure/Data/ChildReads.cs), um único lote define tenant e empresa localmente, lê a marca e carrega os modelos por posição e ID. Essa leitura também atende a resposta após uma gravação.
- Na lista, o contexto da página expira ao terminar o primeiro lote. O segundo lote volta a definir as duas chaves antes de consultar os modelos e, quando necessário, o total. Uma página vazia além do fim ainda exige contagem. A lista mantém filtros explícitos e o vínculo de cada filho à marca.
- As escritas usam a transação autenticada, incluindo a validação da referência de um produto, a auditoria e a exclusão lógica. A [sincronização](../../../core/src/Decisao.Core.Api/Features/Sync/Feed/ResourceSyncEntity.cs) continua apresentando os modelos dentro da marca, no contexto da transação da página. Os modelos não ganham uma entidade independente no cursor.

## Homologação e reversão

Verifique a migração no diário do DbUp e a versão de todas as instâncias. Use o papel operacional sem superusuário, propriedade das tabelas ou `BYPASSRLS`. Nenhuma linha deve ficar visível sem contexto. Como o papel consegue atribuir parâmetros à própria sessão, o piloto protege contra falhas de filtragem na aplicação e depende de um contexto confiável.

```sql
SELECT c.relname, p.polname, c.relrowsecurity, c.relforcerowsecurity
FROM pg_policy p
JOIN pg_class c ON c.oid = p.polrelid
WHERE c.oid IN ('public.brand'::regclass, 'public.brand_model'::regclass)
ORDER BY c.relname, p.polname;
```

Uma instância antiga pode apresentar a lista vazia ou perder os modelos na resposta se a ativação for antecipada. Em homologação dedicada, habilite as duas políticas em uma transação depois de atualizar as instâncias.

```sql
BEGIN;
ALTER TABLE public.brand ENABLE ROW LEVEL SECURITY, FORCE ROW LEVEL SECURITY;
ALTER TABLE public.brand_model ENABLE ROW LEVEL SECURITY, FORCE ROW LEVEL SECURITY;
COMMIT;
```

Valide a empresa irmã, um tenant distinto, gravação, ordem dos modelos, exportação, vínculo a produto, exclusão, restauração e retomada da sincronização. Compare os IDs de marcas e modelos com os dados de referência. Para reverter a ativação antes de retornar a um binário anterior, execute com o proprietário das tabelas.

```sql
BEGIN;
ALTER TABLE public.brand_model DISABLE ROW LEVEL SECURITY, NO FORCE ROW LEVEL SECURITY;
ALTER TABLE public.brand DISABLE ROW LEVEL SECURITY, NO FORCE ROW LEVEL SECURITY;
COMMIT;
```

## Método

O [cliente](measure.mjs) cria duas empresas com 21 marcas de nomes iguais e três modelos distintos por marca em cada banco. Cada execução verifica primeiro o executável anterior sem RLS nessas tabelas e depois o atual com cada política isolada e com ambas. Em cada configuração, 32 tarefas alternam as empresas, conferem os modelos da própria página e exigem 404 no detalhe da outra empresa. Ao final, o cliente desativa as políticas e verifica novamente as respostas do binário anterior.

São nove rodadas medidas após uma rodada de aquecimento, com ordem alternada dos três cenários. Cada bloco descarta três chamadas e mede dez leituras HTTP sequenciais, incluindo leitura e descompressão. A página cheia tem 20 marcas e a parcial tem uma. O cliente compara o corpo completo das páginas e do detalhe e, na sincronização, os eventos de marca e a ordem dos modelos. A troca por DDL pode interferir no planejamento. Os catálogos pequenos e as chamadas sequenciais limitam a extrapolação para produção.

## Resultado

Nos três bancos descartáveis, as 3.240 leituras medidas preservaram os dados esperados. As tentativas de detalhe cruzado receberam 404 nas quatro configurações, com 96 tentativas por configuração, fora das medições de latência. A tabela mostra p50 / p95 em ms, com 270 amostras por célula.

| Leitura | Anterior | Atual com políticas inativas | Atual com ambas ativas |
|---|---:|---:|---:|
| Página cheia | 2,242 / 3,521 | 2,299 / 3,635 | 2,515 / 4,092 |
| Página parcial | 1,367 / 2,153 | 1,396 / 2,478 | 1,458 / 2,415 |
| Detalhe | 1,521 / 2,274 | 1,530 / 2,433 | 1,626 / 2,910 |
| Sincronização inicial | 5,731 / 7,596 | 4,111 / 7,346 | 4,269 / 7,275 |

Com o mesmo binário, ativar as duas políticas aumentou o p95 da página cheia em 0,46 ms e o do detalhe em 0,48 ms. O p95 da sincronização ficou próximo nas duas configurações. Reavaliar as páginas cheias e o detalhe com carga concorrente antes da ativação.

Passaram 381 testes do Core, incluindo [escopo e referência em produto](../../../core/tests/Decisao.Core.Api.Tests/Features/BrandScopeTests.cs), [restauração e auditoria](../../../core/tests/Decisao.Core.Api.Tests/Features/CatalogRecoveryTests.cs) e [sincronização paginada](../../../core/tests/Decisao.Core.Api.Tests/Features/SyncTests.cs). O [teste nativo](../../../core/tests/native-smoke.sh) validou o banco vazio, a repetição sem mudanças, a atualização da versão anterior e a troca para a empresa irmã. A publicação emitiu o aviso IL2104 de Dapper.AOT.

## Reprodução

Consulte os [pré-requisitos](../../access/saturation/README.md#reprodução) e defina `before` e `after` com os caminhos absolutos dos executáveis Linux x64 Native AOT. Para conferir as séries [1](http-1.jsonl), [2](http-2.jsonl) e [3](http-3.jsonl), execute `python3 -B bench/rls/catalog/summary.py bench/rls/brands`. Para repetir a carga a partir da raiz, use os comandos abaixo.

```bash
out=$(mktemp -d)
mkdir "$out/brands"
for i in 1 2 3; do
    BENCH_CONTROL=brand-scope bash bench/access/saturation/run.sh "$before" "$after" shared > "$out/brands/http-$i.jsonl"
done
python3 -B bench/rls/catalog/summary.py "$out/brands"
```

| Binário | SHA-256 |
|---|---|
| Anterior | `386b09184b5d454e44c3b909c69958b643a70744c16411faae303b401ce89297` |
| Atual | `d5681b7f8f34fff850cc4f001d7af749791c3ff2f6452a5cd26996a504df19d1` |

## Carga concorrente

O [ensaio local](load.jsonl) usou o mesmo binário D64 nos dois processos e alternou as duas políticas juntas no mesmo banco descartável. Cada combinação teve quatro rodadas de 128 leituras medidas, após uma leitura de aquecimento por cliente. A ordem de ativação inverteu a cada rodada. Foram 8.192 leituras medidas, alternando dois tenants com 21 marcas e três modelos por marca. O cliente conferiu os bytes da resposta ou, na sincronização, as alterações de marcas e a ordem dos modelos. O tempo de cada requisição inclui descompressão. A vazão inclui a validação no cliente.

A tabela apresenta as medianas das quatro janelas. Cada par mostra o resultado com políticas desativadas e depois ativas.

| Rota | Clientes | Req/s | p50 em ms | p95 em ms |
|---|---:|---:|---:|---:|
| Página cheia | 8 | 1.977 / 1.951,5 | 3,53 / 3,43 | 6,36 / 6,23 |
| Página cheia | 32 | 2.005 / 2.447 | 12,80 / 11,62 | 25,56 / 20,67 |
| Página parcial | 8 | 2.182,5 / 1.917 | 3,24 / 3,76 | 6,33 / 6,94 |
| Página parcial | 32 | 2.175 / 2.128,5 | 12,77 / 13,64 | 22,92 / 21,96 |
| Detalhe | 8 | 2.606 / 2.479 | 2,85 / 3,04 | 4,58 / 5,38 |
| Detalhe | 32 | 3.050 / 2.390 | 8,38 / 10,84 | 17,44 / 20,71 |
| Sincronização | 8 | 553 / 552,5 | 13,61 / 13,39 | 18,44 / 19,10 |
| Sincronização | 32 | 450 / 627 | 65,77 / 46,23 | 92,23 / 61,99 |

O detalhe perdeu vazão e teve p95 maior nas duas concorrências. As janelas curtas em um único banco mostram variação alta. Repetir em homologação com janelas mais longas e inspecionar os planos do detalhe antes da ativação.

```bash
BRAND_LOAD=1 BENCH_CONTROL=brand-scope bash bench/access/saturation/run.sh "$after" "$after" shared
```

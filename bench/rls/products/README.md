# Produtos e referências sob concorrência

A [D66](../../../docs/architecture/DECISIONS.md) estende o piloto à tabela de produtos. A [migração 0009](../../../core/src/Decisao.Core.Api/Migrations/0009_ProductScope.sql) instala a política desativada. A view `active_product` já usa `security_invoker` e o índice `ix_product_tenant_company` consta do [esquema inicial](../../../core/src/Decisao.Core.Api/Migrations/0001_InitialCore.sql).

## Método

O [ensaio HTTP](measure.mjs) usa dois tenants em PostgreSQL 18 descartável. Cada um tem 21 produtos com saldo, 21 marcas com três modelos cada e uma categoria pai com 21 filhas. A criação ocorre com as políticas do ensaio ativas. A região medida alterna os dois tenants, verifica os bytes recebidos contra a referência de cada um e testa separadamente o 404 de detalhes de outra empresa.

Cada combinação de rota e concorrência tem quatro pares de janelas em ordem alternada. Há uma requisição de aquecimento por cliente antes de cada janela. São 2.048 leituras por janela de marca e 512 nas demais. A vazão inclui a validação no cliente. O p95 inclui a descompressão. Os tempos SQL são a soma dos tempos das consultas de marca e modelo ou de contagem e página de saldos em `pg_stat_statements` dividida pelo número de requisições. Cada janela confere duas consultas por requisição. Os tempos SQL excluem autenticação, transporte e serialização.

Os comandos partem da raiz com os caminhos dos binários Native AOT da D65 em `old`, da D66 antes da alteração dos saldos em `mid` e da D66 final em `bin`. Cada execução cria um banco novo.

```bash
export BENCH_CONTROL=product-scope
bash bench/access/saturation/run.sh "$old" "$old" shared >before.jsonl
COMPARE_ROUTE=brand bash bench/access/saturation/run.sh "$old" "$mid" shared >compare.jsonl
PRODUCT_ONLY=1 bash bench/access/saturation/run.sh "$mid" "$mid" shared >product.jsonl
STOCK_PLANS=1 bash bench/access/saturation/run.sh "$mid" "$mid" shared >plans.jsonl
COMPARE_ROUTE=stock bash bench/access/saturation/run.sh "$mid" "$bin" shared >balance.jsonl
PRODUCT_ONLY=1 bash bench/access/saturation/run.sh "$bin" "$bin" shared >isolated.jsonl
bash bench/access/saturation/run.sh "$bin" "$bin" shared >after.jsonl
python3 -B bench/rls/products/summary.py .
```

No [primeiro ensaio](before.jsonl), o controle alterna as políticas de marcas, modelos, unidades e categorias. No [último](after.jsonl), alterna também produtos. A [comparação entre binários](compare.jsonl) mantém as políticas ativas e alterna o binário que lê a marca. O [ensaio isolado](product.jsonl) alterna apenas a política de produtos, mantendo ativas as quatro anteriores.

A [comparação de saldos](balance.jsonl) alterna a consulta original e a nova com as cinco políticas ativas. A [repetição isolada](isolated.jsonl) testa a política de produtos no binário final. Cada par na saída de [summary.py](summary.py) informa as medianas das quatro janelas com políticas desativadas e ativas, ou com binário anterior e atual nas comparações diretas. Evite comparar vazões absolutas de bancos diferentes.

## Diagnóstico

Com 32 clientes, o detalhe de marcas na D65 passou de 2.584 para 2.227 req/s ao ativar as políticas. A consulta da marca e a de seus modelos resolviam a empresa pelo documento em cada comando. Passar os dois UUIDs autenticados diretamente reduziu os acessos a blocos em cache de oito para quatro. No mesmo banco com RLS ativo, a execução SQL caiu de 308 para 206,5 µs por requisição e o p95 HTTP caiu de 22,95 para 18,89 ms.

O primeiro teste isolado de produtos mostrou queda de 1.324,5 para 612,5 req/s nos saldos com 32 clientes. O [EXPLAIN ANALYZE](plans.mjs) com papel de aplicação e plano genérico forçado reproduziu um plano caro. Nos [planos resumidos](plans.jsonl), cada nó registra operação, relação, repetições, linhas por repetição e blocos em cache. O plano original com RLS sondou o índice de produtos 462 vezes para combinar 21 saldos e 22 categorias. Acrescentar a chave de tenant ao JOIN manteve as 462 sondagens. Usar também `= ANY(ARRAY(...))` para calcular o conjunto de categorias uma vez reduziu as sondagens a uma e os acessos a blocos da página de 991 para 104. A consulta mantém os filtros de loja e depósito e usa a mesma condição na contagem. Esse plano específico pode variar com as estatísticas, o volume e os parâmetros.

## Ativação e reversão

Antes de ativar, validar todas as instâncias e tarefas que acessam produtos, incluindo as que gravam movimentos com verificação de referências. Conferir o papel de operação sem privilégios de superusuário ou BYPASSRLS. Em homologação, testar leitura por código, custos restritos, troca de empresa, estoque, vendas, exclusão lógica, restauração e sincronização. Comparar latência e vazão em bases representativas. Para voltar a um binário anterior, primeiro desativar a política de produtos e remover a opção FORCE nessa tabela. Manter a política instalada e o histórico do DbUp intacto.

## Resultados com o filtro ajustado

Na comparação direta com as cinco políticas ativas e 32 clientes, a mediana da vazão dos saldos passou de 503 para 997 req/s. A mediana do p95 caiu de 90,65 para 48,24 ms. O tempo SQL médio por requisição na janela mediana caiu de 24,37 para 4,63 ms e os acessos a blocos em cache da contagem e da página passaram de 1.911 para 213,5.

O custo da política de produtos ainda varia por rota. Na repetição isolada com 32 clientes, o p95 passou de 37,17 para 38,98 ms na busca e de 37,16 para 40,23 ms nos saldos. As quatro janelas curtas sobre um catálogo pequeno servem para investigar planos de execução. Para decidir a ativação, repetir com distribuição realista de saldos por depósito, volume de produtos e profundidade da árvore.

| Binário linux-x64 | SHA-256 |
|---|---|
| D65 | `bcebd0ef87a5cb317b9d874a04de8e4a584d6d232909743addab1a8e1b91e6f0` |
| D66 antes do ajuste de saldos | `dfeb166ab2010c9e3653e3b023d46f5631b4c5c8a320f2487e1bb3ef7c0c97a1` |
| D66 final | `ac216339b55ef6c559cfb775900bdb04506360380ff65211509704eee6c42d2f` |

Os seis ensaios somaram 237.568 leituras medidas. No binário final com 32 clientes, alternando as cinco políticas juntas, a vazão de unidades passou de 2.276 para 2.343,5 req/s e o p95 de 21,51 para 22,35 ms. A árvore de categorias passou de 1.952,5 para 1.893 req/s e de 24,89 para 26,74 ms. Consulte todas as medianas com `python3 -B bench/rls/products/summary.py` a partir da raiz.

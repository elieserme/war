# Escopo de empresa em relatórios e cadastros

## Resultados de 25/12/2026

As 16.384 respostas medidas corresponderam à referência. Cada par mostra o valor anterior e o atual.

| Rota | Clientes | Req/s | p95 HTTP (ms) | Execução SQL média (ms) | Blocos por consulta |
|---|---:|---:|---:|---:|---:|
| Vendas por período, CSV | 8 | 326 → 686 | 39,43 → 16,06 | 15,683 → 2,330 | 721 → 221 |
| Vendas por período, CSV | 32 | 311 → 847 | 155,63 → 62,34 | 42,682 → 3,546 | 710 → 221 |
| Lixeira de perguntas | 8 | 1.288 → 1.459 | 10,19 → 9,08 | 0,620 → 0,198 | 16 → 8 |
| Lixeira de perguntas | 32 | 1.616 → 1.622 | 31,90 → 34,02 | 0,937 → 0,251 | 16 → 8 |

O p95 HTTP do relatório melhorou nos quatro bancos com as duas concorrências. Na lixeira com 32 clientes, o p95 aumentou em três dos quatro bancos, cerca de 6,6% no agregado. A consulta consumiu menos tempo de execução e a vazão ficou praticamente estável. O ensaio não isola a causa da variação de latência HTTP. Investigar a rota com carga sustentada em homologação.

## Estratégia

A API passou a usar os dois UUIDs do contexto autenticado diretamente em 77 filtros SQL antes baseados nas funções `core_tenant` e `core_company`. Nessas consultas, um teste de existência independente das linhas de negócio preserva o filtro de empresa não excluída. A autenticação e a validação do vínculo continuam responsáveis pelo acesso. Os filtros dinâmicos de estoque e a árvore de categorias também recebem o contexto autenticado.

Outros 192 filtros com código de empresa usam uma subconsulta independente para obter em conjunto os dois UUIDs. A condição compara o par de colunas da linha de negócio com o par da mesma empresa. Outros 24 filtros restritos ao tenant continuam abrangendo as empresas desse tenant. Não foi adicionado cache de autorizações. As contagens são de ocorrências no código e não correspondem ao número de rotas. Ainda há funções de resolução em inserções, na contagem de usuários e na verificação de saúde.

## Método

O [cliente](measure.mjs) compara dois binários Native AOT Linux x64 com pool de 20 conexões por processo, no mesmo host, sem reservar CPU. A referência inclui a [otimização anterior da sincronização](../sync/company/scope/README.md). Cada uma das quatro execuções usa um PostgreSQL 18 descartável com 32 empresas de tenants distintos. O [preparo](../catalog/load/measure.mjs) ativa as políticas da D62 para centros de custo e perguntas de ordens de serviço. Não há índice experimental.

Cada empresa recebe 250 vendas sintéticas concluídas em janeiro de 2026 e 100 perguntas. O cliente exclui uma pergunta por empresa, alternando a API que grava. O relatório de vendas em CSV mede o caminho com parâmetros UUID. A lixeira de perguntas mede a resolução conjunta a partir do código. O cliente verifica a quantidade de linhas, o prefixo da empresa e a igualdade dos corpos descomprimidos com a referência. Essa carga cobre duas rotas, sem extrapolação para toda a API.

Cada bloco usa 8 ou 32 clientes simultâneos, aquece com 128 requisições e mede 512. A ordem dos binários e das concorrências muda a cada banco. O [resumo](summary.py) reúne os tempos individuais para o p95 HTTP e divide a quantidade de requisições pelo tempo total dos blocos. Os contadores de `pg_stat_statements` são zerados após o aquecimento e isolam a consulta principal da rota. O tempo SQL de execução exclui planejamento. Os blocos incluem acertos em cache e leituras.

## Reprodução

Para conferir as amostras arquivadas, execute `python3 bench/rls/bindings/summary.py`. As quatro últimas colunas mostram os p95 HTTP por banco. Para repetir, use Linux, Podman, cliente PostgreSQL, Node, Python 3 e dois binários compilados com .NET 11. Defina `before` e `after` com os caminhos absolutos dos executáveis antes e depois da alteração. Na raiz do projeto, execute em ambiente isolado.

```sh
set -e
work=$(mktemp -d)
for i in 0 1 2 3; do
    CATALOG_REVERSE="$((i % 2))" BENCH_CONTROL=scope-queries \
        bash bench/access/saturation/run.sh "$before" "$after" shared > "$work/run-$i.jsonl"
done
python3 bench/rls/bindings/summary.py "$work"
```

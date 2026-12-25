# Sincronização em lotes e escritas concorrentes

O [ensaio seguinte](../company/README.md) mede alterações e exclusões na mesma empresa.

## Método

O [ensaio](measure.mjs) compara duas APIs Native AOT Linux x64 com pool de 20 conexões, na mesma máquina, com o mesmo PostgreSQL 18 descartável por execução. A [carga](../../catalog/load/measure.mjs) cria 32 tenants com uma empresa cada, 2.000 perguntas e 2.000 centros de custo por empresa. As políticas da D62 ficam ativas durante as medições. Os lotes agrupam até três consultas de posições de entidades permitidas na mesma transação. A primeira página dessa carga passa de nove envios de consultas de posições para três, mantendo os nove SELECTs. Um lote pode ler posições adicionais que a página não consome.

Cada execução alterna entre os índices originais e um índice parcial de perguntas em `(tenant_id, company_uuid, updated_at, id)` com `deleted_at is null and updated_at is not null`. Antes de cada cenário de índice há um `VACUUM (ANALYZE)` das perguntas. A segunda execução inverte a ordem de índices, concorrências e binários. Os planos registrados são diagnósticos com limite 77 e constantes. Os contadores de execução vêm de `pg_stat_statements` após zerar as estatísticas de aquecimento.

Cada bloco aquece com 128 leituras e mede 960 primeiras páginas desktop de 100 itens. Com 8 ou 32 clientes totais, há dois cenários. No primeiro todos leem. No segundo, dois clientes fazem 128 inclusões cada via POST em `/v1/service-order-questions`. Os demais leem em 30 empresas distintas das duas que escrevem. A concorrência exercita recursos compartilhados e manutenção do índice. Não mede disputa pela mesma linha. O contador de sobreposição registra POSTs concluídos antes da última leitura.

A [série curta](./) usou 192 leituras e 32 inclusões por escritor. Nela o p95 de leitura com 32 clientes, sem índice adicional e sem escritas, passou de 138,3 para 186,1 ms com lotes. As duas execuções indicaram sentidos opostos. A [série ampliada](extended/) aumenta a amostra e mantém os demais controles.

O cliente confere o aumento da contagem de registros de auditoria de perguntas por cenário de índice. Compara cada leitura byte a byte com a referência. Nas empresas que escrevem, compara a sequência completa de IDs de perguntas entre binários antes dos blocos e, após a janela de cinco segundos, confere nos dois binários o conjunto e a quantidade de inclusões desde o cursor anterior. O p95 usa as amostras reunidas das duas execuções. A vazão de leitura usa o tempo até a última leitura em cada bloco e exclui o tempo restante de escritas.

## Reprodução

Na raiz do repositório com .NET 11, Node, Python 3, Podman e cliente PostgreSQL, execute em máquina de teste isolada.

```sh
set -e
work=$(mktemp -d)
bash bench/rls/timing/build.sh "$work/original" sequential
dotnet publish core/src/Decisao.Core.Api -r linux-x64 -c Release -o "$work/batch"
export SYNC_EXTENDED=1  # 0 para a série curta
for i in 0 1; do
    CATALOG_REVERSE="$i" BENCH_CONTROL=sync-batch bash bench/access/saturation/run.sh \
        "$work/original/out/Decisao.Core.Api" "$work/batch/Decisao.Core.Api" shared > "$work/run-$i.jsonl"
done
python3 bench/rls/sync/batch/summary.py "$work"
```

## Resultados de 25/12/2026

A série ampliada mediu 30.720 leituras e 4.096 inclusões. A curta mediu 6.144 leituras e 1.024 inclusões. As comparações de respostas, os testes de retomada e a contagem de auditoria passaram nos quatro bancos. Os pares abaixo mostram a versão sequencial e a versão em lotes, nessa ordem, na série ampliada.

| Clientes | Escritores | Índice adicional | GET/s | p95 GET em ms | p95 POST em ms |
|---:|---:|:---|---:|---:|---:|
| 8 | 0 | Sem | 303 → 253 | 36,2 → 52,5 | — |
| 8 | 0 | Com | 426 → 349 | 27,4 → 37,1 | — |
| 8 | 2 | Sem | 149 → 163 | 69,4 → 63,0 | 41,8 → 41,5 |
| 8 | 2 | Com | 179 → 193 | 52,9 → 53,9 | 39,1 → 41,4 |
| 32 | 0 | Sem | 305 → 407 | 129,7 → 111,8 | — |
| 32 | 0 | Com | 371 → 506 | 129,5 → 93,0 | — |
| 32 | 2 | Sem | 251 → 281 | 164,0 → 144,2 | 127,7 → 121,8 |
| 32 | 2 | Com | 288 → 329 | 155,8 → 129,8 | 123,3 → 119,7 |

Mantemos os lotes no Core para priorizar leituras sob concorrência. Sem o índice experimental, o p95 com escritas caiu nas duas execuções de cada série, nas duas concorrências. A regressão agregada com oito leitores sem escritas na série ampliada variou conforme a ordem. Na primeira execução, sem índice adicional, o p95 passou de 35,7 para 59,3 ms. Na segunda, de 36,6 para 33,9 ms. Revalidar com tráfego representativo antes de publicar.

O índice ocupou de 4,76 a 4,83 MiB e reduziu os blocos acessados por consulta de posições de perguntas de 1.167 para cerca de 5. Com lotes e 32 clientes na carga com escritas, a execução média dessa consulta caiu de 12,372 para 0,461 ms. Nessa concorrência, apenas 142 dos 512 POSTs sem índice e 127 com índice terminaram antes da última leitura dos respectivos blocos. Os percentis de POST incluem a cauda após as leituras. Com oito clientes houve sobreposição de todos os POSTs.

O índice segue experimental. A carga usa inclusões em empresas separadas, após manutenção da tabela. Em homologação, medir também atualizações e exclusões na mesma empresa, com distribuição real de páginas e manutenção automática, antes de decidir pela migração ou ampliar o RLS. O pool de 20 e a serialização permanecem iguais.

Para consultar as duas séries arquivadas, execute `python3 bench/rls/sync/batch/summary.py` e `python3 bench/rls/sync/batch/summary.py bench/rls/sync/batch/extended`. As duas últimas colunas mostram o p95 de cada execução em separado.

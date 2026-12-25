# Índice de sincronização sob alterações na mesma empresa

## Resultados de 25/12/2026

Nos quatro bancos locais, 22.401 páginas medidas, 1.536 atualizações e 1.536 exclusões lógicas passaram pelas verificações do ensaio. A retomada pelo cursor foi repetida em cada empresa. Não houve perguntas duplicadas ou ausentes, acesso cruzado aceito ou divergência na contagem de auditoria.

| Clientes | Índice adicional | Páginas | GET/s | GET p95 (ms) | PUT p95 (ms) | DELETE p95 (ms) | SQL médio (ms) | Blocos por consulta | WAL por escrita (bytes) |
|---:|:---|---:|---:|---:|---:|---:|---:|---:|---:|
| 8 | Sem | 1.599 | 172 | 87,7 | 61,4 | 59,7 | 4,964 | 1.171,8 | 2.007 |
| 8 | Com | 1.863 | 181 | 89,2 | 60,6 | 70,4 | 0,340 | 51,3 | 2.176 |
| 32 | Sem | 9.012 | 275 | 178,1 | 137,0 | 146,8 | 10,928 | 1.172,2 | 1.876 |
| 32 | Com | 9.927 | 371 | 160,8 | 127,7 | 139,8 | 0,509 | 51,3 | 2.303 |

Com 32 clientes, o ganho agregado de vazão foi de aproximadamente 35%. O p95 de leitura caiu em dois bancos e subiu nos outros dois. Na ordem das execuções, passou de 85,1 para 169,2 ms, de 212,2 para 174,4 ms, de 163,5 para 169,3 ms e de 159,1 para 99,2 ms. Com oito clientes o p95 agregado das exclusões aumentou 18%. Os percentis agregados dão mais peso aos blocos com mais respostas.

O índice reduziu o custo da consulta de posições nas duas concorrências, com aumento do WAL médio por escrita. Mantê-lo experimental até repetir em homologação com recursos estáveis, distribuição representativa de operações e janelas de duração fixa. A carga local usa um único proprietário por empresa e apenas primeiras páginas durante as escritas. O teste de retomada ocorre depois. Não houve alteração de migração ou ampliação do RLS.

A [série com cota de CPU e duração fixa](fixed/README.md) repete a comparação com 16 janelas de seis segundos.

## Método

O [cliente](measure.mjs) usa o Core Native AOT em lotes com pool de 20 conexões, um PostgreSQL 18 descartável por execução e as políticas da D62 ativas. A [carga sintética](../../catalog/load/measure.mjs) cria 32 tenants com uma empresa cada, 2.000 perguntas e 2.000 centros de custo por empresa. Cada bloco usa uma empresa ainda intacta. O segundo e o quarto bancos invertem a ordem dos índices e das concorrências. A manutenção automática fica habilitada, sem VACUUM manual.

O índice parcial experimental cobre `(tenant_id, company_uuid, updated_at, id)` em `service_order_question` quando `deleted_at is null and updated_at is not null`. Ele só existe nos bancos do ensaio. O binário e os demais índices permanecem iguais.

- O cliente percorre o feed inicial, guarda o cursor e verifica que outro tenant recebe 404 ao consultar e tentar excluir perguntas da empresa. Aquece com pelo menos 128 leituras e zera as estatísticas SQL.
- Dos 8 ou 32 clientes, um envia 96 PUTs e outro envia 96 DELETEs em IDs alternados das primeiras 192 perguntas. Os demais leem a primeira página de 100 itens até os dois escritores terminarem. Os registros são distintos. O teste mede concorrência na mesma empresa sem disputa de escrita pela mesma linha.
- Cada página precisa manter o tamanho, trazer perguntas da empresa sem duplicações e preservar o conteúdo esperado. Depois da janela de estabilização, duas leituras a partir do mesmo cursor inicial devem reproduzir exatamente os IDs, valores alterados e exclusões. O cursor final deve esgotar as alterações de perguntas. O banco deve confirmar as exclusões lógicas e um registro de auditoria por alteração com usuário, ação, empresa, tenant e valor correspondentes.
- O volume de GETs varia conforme a duração das escritas. A vazão divide a contagem pelo tempo dos blocos, incluindo as últimas leituras em andamento. Os percentis reúnem as amostras individuais. O tempo SQL e os blocos compartilhados por consulta de posições vêm de `pg_stat_statements`. O WAL por escrita considera os comandos UPDATE da tabela, inclusive exclusão lógica. Checkpoints e imagens completas de páginas podem afetar o volume.

## Reprodução

Para ler os resultados arquivados, execute `python3 bench/rls/sync/company/summary.py`. Para repetir na raiz do repositório em ambiente isolado com .NET 11, Podman, cliente PostgreSQL, Node e Python 3, use os comandos abaixo. Considere válidos apenas arquivos de execuções encerradas com sucesso, pois as verificações de retomada e auditoria ocorrem após o último bloco.

```sh
set -e
work=$(mktemp -d)
dotnet publish core/src/Decisao.Core.Api -r linux-x64 -c Release -o "$work/api"
api="$work/api/Decisao.Core.Api"
for i in 0 1 2 3; do
    CATALOG_REVERSE="$((i % 2))" BENCH_CONTROL=sync-company bash bench/access/saturation/run.sh \
        "$api" "$api" shared > "$work/run-$i.jsonl"
done
python3 bench/rls/sync/company/summary.py "$work"
```

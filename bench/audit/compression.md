# Compactação da auditoria do Core em 24/12/2026

## Ensaio de armazenamento

O [executor](run.sh) inicia o Core em Release JIT com as migrações 0001 e 0002 em PostgreSQL 18.7 Linux x64 com LZ4. A [carga sintética](seed_compression.py) cadastra 500 produtos e vende carrinhos de 1, 10, 100 e 500 itens em cinco ciclos. Medimos os 11.974 eventos de linha e os 1.021 registros de revisão gerados, incluindo a preparação. Não usamos dados de clientes.

O [ensaio SQL](compression.sql) copia as mesmas linhas em tabelas com os índices originais, sem gatilhos nem chaves estrangeiras. Usa tabelas com WAL e desfaz a transação ao final. Recria os valores JSONB em memória para que o PostgreSQL possa aplicar o método testado. Compara cada linha pela chave e por todos os campos com a origem. Uma execução de aquecimento e quatro medidas por configuração, alternando a ordem. Valores abaixo são medianas das [amostras](compression.jsonl).

- Espaço total inclui índices e TOAST. WAL corresponde ao `INSERT` medido por `EXPLAIN (ANALYZE, WAL, TIMING OFF)`.
- Escrita inclui leitura da origem e preparação do JSONB. Leitura mede uma varredura imediatamente após a carga, convertendo todos os snapshots para texto no servidor, sem transmissão HTTP.
- `default` usa PGLZ com configurações de armazenamento padrão. Os números nos nomes das variantes representam o alvo de tamanho da linha em bytes (`toast_tuple_target`). O sufixo `main` usa `STORAGE MAIN` nas colunas JSONB. Todas as configurações preservaram o conteúdo das linhas.
- A distribuição é específica de um catálogo com vendas à vista. Dados com campos livres, documentos muito maiores e outras proporções de atualizações podem produzir resultados diferentes.

| Tabela | Configuração | Linhas com compactação | MiB totais | MiB de WAL | Escrita (ms) | Leitura (ms) |
|---|---|---:|---:|---:|---:|---:|
| `audit_logs` | `default` | 542 | 15,45 | 16,82 | 141,76 | 37,92 |
| `audit_logs` | `lz4` | 542 | 15,48 | 16,84 | 127,25 | 37,05 |
| `audit_logs` | `lz4_1024` | 542 | 15,36 | 16,75 | 147,57 | 44,64 |
| `audit_logs` | `lz4_512_main` | 542 | 15,31 | 16,75 | 142,42 | 34,89 |
| `audit_logs` | `lz4_768` | 542 | 15,34 | 16,82 | 153,37 | 58,69 |
| `audit_logs` | `pglz_1024` | 542 | 15,30 | 16,73 | 160,96 | 49,70 |
| `audit_logs` | `pglz_512_main` | 542 | 15,30 | 16,73 | 157,86 | 37,11 |
| `audit_logs` | `pglz_768` | 542 | 15,34 | 16,81 | 162,42 | 52,98 |
| `audit_record` | `default` | 15 | 1,41 | 1,46 | 25,57 | 10,13 |
| `audit_record` | `lz4` | 15 | 1,41 | 1,46 | 14,75 | 9,61 |
| `audit_record` | `lz4_1024` | 15 | 1,41 | 1,46 | 13,91 | 10,04 |
| `audit_record` | `lz4_512_main` | 15 | 1,41 | 1,46 | 12,35 | 9,06 |
| `audit_record` | `lz4_768` | 15 | 1,41 | 1,46 | 19,85 | 8,87 |
| `audit_record` | `pglz_1024` | 15 | 1,41 | 1,47 | 25,22 | 10,04 |
| `audit_record` | `pglz_512_main` | 15 | 1,41 | 1,46 | 25,69 | 9,99 |
| `audit_record` | `pglz_768` | 15 | 1,41 | 1,47 | 27,32 | 10,25 |

Alterar os alvos de tamanho reduziu o espaço de `audit_logs` em menos de 1% na melhor configuração. A quantidade de linhas com algum snapshot compactado ficou constante. Em `audit_record`, apenas 15 registros foram compactados e o espaço total permaneceu igual. O LZ4 reduziu o tempo de gravação das revisões de 25,6 para 14,8 ms usando os alvos padrão.

## Diferenças entre os estados

O [protótipo](delta.sql) conserva o estado novo inteiro e guarda os campos antigos que diferem, com um indicador de formato. Cada evento é independente. Se a operação adicionou chaves, os valores não são objetos ou falta um estado, conserva o conteúdo integral. A comparação dos campos usa texto JSONB para preservar inclusive a escala dos números. A validação cobre campos ausentes, nulos SQL e JSON, listas e objetos aninhados. Também confere cada registro reconstruído contra o original, inclusive ambos os snapshots em texto.

Dos 11.974 eventos, 4.196 admitiram esse formato. Em seis repetições alternadas após aquecimento, a mediana de espaço caiu de 15,45 para 13,30 MiB (13,9%) e a de WAL de 16,82 para 15,31 MiB (9,0%). A escrita subiu de 128,6 para 425,3 ms e a leitura de 39,8 para 50,0 ms. A montagem das diferenças e a reconstrução têm custos próprios. O protótipo exigiria adaptar consumidores que leem `old_values` diretamente. Ele só existe nas tabelas descartáveis do ensaio.

## Vendas pela API

A [comparação](measure.py) muda apenas a compressão de `audit_record.data` antes das vendas, mantendo `audit_logs` e o gatilho por instrução em ambos os bancos. O cliente alterna AB e BA, com cinco aquecimentos e 30 medidas por tamanho e variante. A [segunda rodada](codecs-reverse.jsonl) inverte a ordem da [primeira](codecs.jsonl). O campo `revision_ms` mede o tempo médio por venda da instrução de escrita de revisão em `pg_stat_statements`, incluindo o processamento no banco. Os tempos HTTP incluem toda a resposta. Cada par mostra PGLZ → LZ4 em milissegundos.

| Rodada | Itens | Revisão SQL média | HTTP p50 | HTTP p95 |
|---:|---:|---:|---:|---:|
| 1 | 1 | 0,592 → 0,622 | 27,222 → 28,603 | 36,392 → 36,450 |
| 1 | 10 | 0,681 → 0,529 | 48,401 → 47,509 | 54,346 → 57,590 |
| 1 | 100 | 1,488 → 0,909 | 314,886 → 295,517 | 382,929 → 372,530 |
| 1 | 500 | 4,107 → 2,048 | 1479,629 → 1465,058 | 1878,560 → 2902,229 |
| 2 | 1 | 1,560 → 1,297 | 66,721 → 56,380 | 131,523 → 113,595 |
| 2 | 10 | 0,955 → 0,835 | 73,825 → 73,908 | 117,094 → 110,589 |
| 2 | 100 | 1,497 → 0,958 | 332,241 → 335,645 | 383,579 → 389,343 |
| 2 | 500 | 4,478 → 1,861 | 1571,164 → 1551,226 | 1980,006 → 2201,985 |

Em cada banco e rodada, 105 das 140 revisões de venda usaram o método selecionado e 35 ficaram sem compressão. Os 21.385 movimentos de venda tiveram um evento por movimento, com autor e conteúdo conferidos. Os totais financeiros, custos e saldos das variantes coincidiram.

## Recomendação

Manter o armazenamento JSONB atual e o método de compressão configurado no PostgreSQL. O LZ4 reduziu a gravação da revisão de 500 itens em 2,06 a 2,62 ms. Para a venda completa, o p50 melhorou entre 1,0% e 1,3%, enquanto o p95 aumentou 54,5% e 11,2%. A diferença absoluta do WAL por venda ficou abaixo de 0,11% em todos os tamanhos. O p95 com 30 amostras é sensível a variações do ambiente e os dados não permitem atribuir toda a mudança ao método de compressão. O ganho observado no SQL não justifica fixar um método no esquema do Core.

Reavaliar caso o perfil de produção mostre predominância de revisões grandes. Manter os dois estados originais em `audit_logs` e os snapshots integrais em `audit_record`. Nenhum dos ensaios exige alterar a retenção, os índices, o formato de leitura ou as revisões históricas do Core.

## Reprodução

Siga os [pré-requisitos do benchmark de auditoria](README.md#reprodução) com PostgreSQL 18 compilado com LZ4. Execute a partir da raiz, uma rodada por vez. O modo de armazenamento usa a porta 18427. Os comparativos HTTP usam 18421 e 18422. Só os bancos criados nos contêineres temporários recebem as configurações experimentais.

```sh
dotnet build core/Decisao.Core.slnx -c Release
bash bench/audit/run.sh compression > /tmp/compression.jsonl
bash bench/audit/run.sh codecs > /tmp/codecs.jsonl
REVERSE_CODECS=1 bash bench/audit/run.sh codecs > /tmp/codecs-reverse.jsonl
```

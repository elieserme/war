# Primeira gravação de auditoria em 24/12/2026

Adotamos a CTE no Core. Ela grava a revisão e o primeiro snapshot em uma viagem ao PostgreSQL, reduz a baixa individual de 18 para 17 instruções SQL e recebe o ID diretamente da inserção. NpgsqlBatch também usa uma viagem, mas mantém as duas instruções e depende da sequência de identidade no protótipo.

## Resultados

Cada linha compara a referência indicada com a CTE no mesmo banco. Os tempos em milissegundos seguem a ordem referência / CTE. A última coluna indica quantos pares tiveram mediana HTTP menor com a CTE.

| Referência e rodadas | Banco | HTTP p50 | HTTP p95 | SQL de auditoria | Variação pareada | Pares |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Anterior [1](previous-limited-0.jsonl) [2](previous-limited-1.jsonl) | Um núcleo | 18,084 / 16,516 | 43,348 / 28,732 | 1,033 / 0,779 | −12,94% | 18/24 |
| Anterior [1](previous-shared-0.jsonl) [2](previous-shared-1.jsonl) | Sem cota | 15,688 / 16,284 | 29,939 / 27,627 | 0,762 / 0,690 | −2,35% | 12/24 |
| NpgsqlBatch [1](batch-limited-0.jsonl) [2](batch-limited-1.jsonl) | Um núcleo | 16,341 / 16,245 | 32,814 / 32,707 | 0,786 / 0,766 | −2,67% | 13/24 |
| NpgsqlBatch [1](batch-shared-0.jsonl) [2](batch-shared-1.jsonl) | Sem cota | 16,370 / 15,691 | 38,586 / 29,076 | 0,820 / 0,673 | −4,00% | 15/24 |

Com um núcleo, a mediana por par melhorou nas duas rodadas frente à versão anterior. Sem cota, a mediana global de todas as requisições subiu 3,8% e a diferença pareada mudou de direção entre rodadas. A mediana global e a variação pareada resumem as amostras de formas diferentes. O ganho de latência HTTP depende da carga. Diante da proximidade com NpgsqlBatch, o critério decisivo foi a transferência direta do identificador dentro de uma única instrução.

Os [testes de revisão](../../../core/tests/Decisao.Core.Api.Tests/Features/AuditRevisionTests.cs) cobrem várias entidades, atualização após criação, identidade do autor, instante, auditoria desativada e rollback. Os [testes de sincronização](../../../core/tests/Decisao.Core.Api.Tests/Features/SyncTests.cs) cobrem exclusão e restauração com páginas unitárias. Na versão com CTE passaram os 365 testes da API, a matriz de rotas e o teste de fumaça Native AOT Linux x64.

## Implementações

- A [versão anterior](previous.patch) gravava a revisão com `INSERT ... RETURNING id` e enviava outro comando com o identificador para gravar o primeiro snapshot.
- O [protótipo com NpgsqlBatch](batch.patch) envia os dois comandos juntos. A segunda instrução lê `currval('public.audit_revision_id_seq')` na mesma conexão. O experimento depende do nome e das permissões da sequência.
- A [CTE](../../../core/src/Decisao.Core.Api/Infrastructure/Data/DbWriteTx.cs) usa `RETURNING company_uuid, id` como entrada para o primeiro snapshot e devolve `revision_id` à transação. Uma nova revisão ainda não tem registros, por isso o primeiro `INSERT` dispensa tratamento de conflito. As chamadas seguintes mantêm o `ON CONFLICT` anterior. Atualizar uma entidade recém-criada preserva o tipo de criação e troca o snapshot pelo estado mais recente.

As três versões usam o mesmo banco dentro de cada rodada e o mesmo escopo de empresa, usuário, instante e transação. A mudança atinge `audit_revision` e `audit_record`. Os gatilhos de `audit_logs` continuam registrando alterações por linha. O [fluxo de depósitos](../../../core/src/Decisao.Core.Api/Infrastructure/Data/CatalogRecovery.cs) ainda reinicia a revisão para que o cursor possa avançar em páginas unitárias.

## Método

Usamos a [baixa individual](../../mapper/finance/AUDIT.md) como carga de escrita. Cada rodada tem um PostgreSQL 18 descartável, dois executáveis .NET 11 Native AOT Linux x64 e um cliente sequencial. Comparamos a CTE diretamente com cada alternativa, com e sem cota de um núcleo para o banco, invertendo a ordem inicial e a instância que prepara os dados na segunda rodada. O host é compartilhado.

O [cliente](../../mapper/finance/settlement.mjs) alterna 12 pares de blocos por rodada após aquecer cada versão com dez baixas. Um bloco tem dez baixas parciais em parcelas distintas de um título de 20 parcelas. Os estornos ficam fora da medição. O cliente verifica os corpos das respostas de baixa, o saldo da conta, os lançamentos, a lista final de parcelas e o conteúdo de cada revisão na mesma posição do ciclo. As oito rodadas incluem 1.920 baixas cronometradas e 4.160 revisões de atualização verificadas, contando aquecimento e estornos.

A variação pareada é a mediana das razões entre as medianas HTTP dos blocos da CTE e da referência, descontando 100%. Cada par de versões tem 240 amostras por versão e perfil. O p95 usa todas as amostras individuais. O tempo SQL inclui planejamento e execução das instruções de gravação da revisão e do snapshot segundo `pg_stat_statements`, calculado pela mediana das médias por bloco. Ele não inclui a espera de rede. Uma única instrução com CTE registra uma chamada de nível superior. O número de viagens para a primeira revisão decorre das chamadas ao driver. Os resultados HTTP são locais e específicos da baixa individual.

## Reprodução

Na raiz, use os [pré-requisitos](../../access/saturation/README.md#reprodução), o utilitário `patch` e as ferramentas de publicação Native AOT do .NET 11. O [build](build.sh) aplica as diferenças somente em cópias temporárias e usa o [gerador de binários de teste](../../mapper/print/build.sh). Os executáveis contêm uma rota de medição e devem ficar em ambiente isolado. O [executor](run.sh) usa bancos descartáveis e valida as amostras no fim.

```bash
set -e
work=$(mktemp -d)
bash bench/audit/revision/build.sh "$work/build"
bash bench/audit/revision/run.sh "$work/build/previous/out/Decisao.Core.Api" \
    "$work/build/batch/out/Decisao.Core.Api" "$work/build/cte/out/Decisao.Core.Api" "$work/results"
```

Para conferir os dados publicados, execute `python3 bench/mapper/finance/settlement.py --revision bench/audit/revision`.

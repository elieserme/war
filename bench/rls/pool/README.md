# Pool, primeira linha e plano de autorização

**Manter 20 conexões por instância e os índices atuais.** O ganho com 40 conexões na primeira série não se repetiu em blocos mais longos. Antes de mudar o limite, repetir em homologação com o gerador de carga em outro host, tráfego misto e o número esperado de réplicas. Acompanhar CPU do banco, espera no pool e p95 HTTP.

## Resultados locais de 25/12/2026

O [teste HTTP](pool.jsonl) mediu 321.513 pedidos. A tabela mostra requisições por segundo, a faixa entre os quatro blocos, p95 em ms e CPU em núcleos equivalentes.

| Clientes | Pool | Req/s | Faixa de req/s | p95 | CPU da API | CPU do banco |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 8 | 10 | 2.348 | 1.029–3.312 | 5,57 | 2,12 | 2,20 |
| 8 | 20 | 2.052 | 1.042–2.944 | 7,15 | 1,93 | 2,01 |
| 8 | 32 | 1.806 | 637–2.800 | 7,77 | 1,90 | 1,96 |
| 8 | 40 | 2.213 | 1.740–2.462 | 6,26 | 2,07 | 2,08 |
| 32 | 10 | 2.317 | 2.217–3.418 | 21,07 | 2,06 | 2,73 |
| 32 | 20 | 2.375 | 1.972–3.064 | 23,18 | 1,94 | 2,79 |
| 32 | 32 | 2.424 | 1.961–2.779 | 22,32 | 1,90 | 2,84 |
| 32 | 40 | 2.405 | 2.230–2.805 | 22,51 | 2,02 | 2,79 |
| 64 | 10 | 2.057 | 1.627–2.234 | 52,18 | 2,07 | 2,51 |
| 64 | 20 | 2.001 | 1.729–2.290 | 58,05 | 1,74 | 2,54 |
| 64 | 32 | 2.251 | 2.019–2.520 | 50,68 | 1,92 | 2,79 |
| 64 | 40 | 2.462 | 1.894–2.796 | 45,13 | 1,96 | 2,91 |

Com oito clientes, nenhum limite foi atingido pela carga de leitura e ainda houve grande variação entre blocos. Com 32, a diferença entre a maior e a menor mediana de vazão ficou abaixo de 5%. Com 64, o pool de 40 obteve a maior mediana de vazão e o menor p95, com maior uso de CPU do PostgreSQL.

### Repetição com 64 clientes

O [segundo ensaio](repeat.jsonl) usou outro banco descartável e mediu 199.897 pedidos em seis pares de blocos de oito segundos. A ordem de 20 e 40 conexões se inverteu em cada par. Cada bloco teve 600 ms de aquecimento. A tabela apresenta a mediana dos seis blocos por configuração.

| Pool | Req/s | Faixa de req/s | p95 em ms | CPU da API | CPU do banco |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 20 | 2.237 | 1.660–2.627 | 56,60 | 1,86 | 2,70 |
| 40 | 2.089 | 1.414–2.315 | 56,89 | 1,72 | 2,62 |

O pool de 20 teve maior vazão e menor p95 em quatro dos seis pares. A diferença entre as medianas de p95 foi de apenas 0,29 ms. As faixas de vazão se sobrepõem e o resultado mudou de direção entre séries. Não há evidência suficiente para escolher um novo limite padrão.

### Quanto custa a primeira linha

O [teste direto](queries.jsonl) mediu 13.824 leituras no Npgsql. Os valores abaixo são p50 / p95 até a primeira linha em ms, excluindo a aquisição da conexão. A última coluna é o tempo médio de execução do vínculo dentro do PostgreSQL em ms. Não houve novos planejamentos durante a medição.

| Clientes | SELECT 1 | Vínculo | Execução SQL do vínculo |
| ---: | ---: | ---: | ---: |
| 1 | 0,151 / 0,315 | 0,813 / 3,458 | 0,327 |
| 8 | 0,332 / 1,017 | 1,665 / 3,347 | 0,456 |
| 32 | 0,791 / 1,921 | 3,586 / 7,472 | 0,676 |

Com 32 clientes, a aquisição da conexão ainda acrescentou uma mediana de 2,438 ms ao caminho do vínculo, contra 0,551 ms no controle. Esses tempos vêm de consultas diretas e contínuas. O teste HTTP também inclui o processamento da API e o tempo entre pedidos.

### Plano de execução

Nos quatro [planos resumidos](queries.jsonl), a consulta retornou uma linha. Com quatro vínculos, os dois planos fizeram leituras sequenciais e registraram 19 acessos a blocos em cache. Com 3.004 vínculos, 9.006 associações de papéis, 6.002 associações de lojas e 3.004 sessões, ambos registraram 26 acessos em cache e zero leituras de blocos fora do cache.

| Relação ampliada | Índice usado pelos dois planos | Linhas retornadas |
| --- | --- | ---: |
| membership | pk_membership | 1 |
| custom_user | pk_custom_user | 1 |
| membership_role | pk_membership_role | 3 |
| membership_store | pk_membership_store | 2 |
| refresh_token | ix_refresh_token_user_id | 1 |

As leituras sequenciais restantes ocorreram em tabelas pequenas de empresa, papéis, assinatura e fatura. O ensaio não justifica um índice adicional ou uma preferência fixa de plano. Antes de rever os índices, medir também empresas com muitas faturas em aberto e usuários com várias sessões históricas.

## Método

Os testes usam o [executor compartilhado](../../access/saturation/run.sh) com PostgreSQL 18 descartável. A [preparação](../membership/seed.mjs) habilita RLS somente em cores, ajusta o plano de teste para duas lojas e três usuários e cria duas empresas fictícias. A empresa medida tem proprietário, vendedor e um usuário com três papéis e duas lojas.

### HTTP

O [cliente](measure.mjs) alterna os três perfis na leitura de uma cor. Quatro instâncias do mesmo Core Native AOT Linux x64 usam limites de 10, 20, 32 e 40 conexões. O PostgreSQL de teste permite 150 conexões para acomodar os quatro pools. Só uma instância recebe carga por vez. O cliente valida o corpo de cada resposta, o 404 entre empresas e a revogação de sessão nas quatro instâncias. O número de consultas do vínculo deve coincidir com o de pedidos medidos.

Após 1,5 s de aquecimento por instância com 64 clientes, cada bloco aquece por 600 ms e mede por 3 s mais o tempo de concluir os pedidos em andamento. Cada cliente aguarda a resposta antes de emitir o próximo pedido. As quatro rodadas alternam a ordem dos níveis de concorrência e colocam cada pool uma vez em cada posição. Cada resultado é a mediana de quatro blocos. Para os percentis, calculamos primeiro o percentil por bloco. A CPU média em núcleos equivalentes é o tempo de CPU dividido pelo tempo de parede, usando o processo da API em `/proc` e o cgroup do PostgreSQL. Um núcleo equivale a 100% de uma CPU lógica.

O cliente grava chamadas, duração em ms, p50, p95 e p99 HTTP em ms, tempos de CPU em segundos e o vetor `db` de `pg_stat_statements` com chamadas, planejamentos, ms de planejamento, ms de execução e linhas. O host é compartilhado e o cliente Node roda no mesmo host. Os blocos curtos medem este cenário local, sem estimar capacidade de produção.

### Comparação Npgsql

A [sonda](QueryProbe.cs) usa o mesmo pool de 20 conexões para `SELECT 1` e para o [SQL do vínculo](../../../core/src/Decisao.Core.Api/Infrastructure/Security/MembershipReader.cs), extraído do código e parametrizado para a sessão com três papéis. A sonda executa isoladamente com a conta da aplicação e confere sessão, vínculo e permissão. O preparo automático usa 256 comandos e dois usos mínimos, como no Core. Cada amostra contém o tempo de aquisição da conexão e o intervalo entre o início de `ExecuteReaderAsync` e a primeira linha em microssegundos. A leitura dos campos para validação ocorre depois de parar o cronômetro.

A sonda aquece cada consulta com 640 chamadas e 32 clientes. Seis rodadas alternam a ordem das consultas e a concorrência. Cada bloco tem 96 aquecimentos e 384 leituras medidas. O total é 2.304 leituras por combinação. O tempo de execução do PostgreSQL já está incluído no intervalo até a primeira linha. A diferença entre as consultas inclui o tamanho dos parâmetros e da resposta, trabalho do driver, transporte, agendamento e execução no banco.

### Planos

O [executor SQL](probe.mjs) prepara a consulta sob o papel da API e executa `EXPLAIN (ANALYZE, BUFFERS, TIMING OFF, FORMAT JSON)` após `ANALYZE`. Comparamos os [planos genérico e personalizado](https://www.postgresql.org/docs/18/sql-prepare.html) em sessões de diagnóstico separadas. A aplicação mantém a escolha automática. Os resultados preservam operação, índice, cardinalidade, repetições e blocos, sem expressões que possam conter identificadores. A [carga adicional](scale.sql) insere 3.000 usuários bloqueados com vínculos, sessões sintéticas, três papéis e duas lojas cada, somente após as medições. Ela testa a seletividade dos índices em uma empresa grande. As tabelas de cobrança e de empresas permanecem pequenas.

## Reprodução

Execute na raiz com os [pré-requisitos do piloto](../PILOT.md#reprodução-local). Os arquivos JSONL recebem somente métricas e planos resumidos.

```bash
set -euo pipefail
work=$(mktemp -d)
dotnet publish core/src/Decisao.Core.Api -c Release -r linux-x64 -o "$work/api"
dotnet build bench/rls -c Release
api=$work/api/Decisao.Core.Api
BENCH_CONTROL=pool bash bench/access/saturation/run.sh "$api" "$api" shared > "$work/pool.jsonl"
POOL_REPEAT=1 BENCH_CONTROL=pool bash bench/access/saturation/run.sh "$api" "$api" shared > "$work/repeat.jsonl"
BENCH_CONTROL=membership-sql bash bench/access/saturation/run.sh "$api" "$api" shared > "$work/queries.jsonl"
python3 bench/rls/pool/summary.py "$work"
```

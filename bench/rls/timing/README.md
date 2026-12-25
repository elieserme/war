# Tempo de leitura de uma cor

Em 25/12/2026, a autorização respondeu por **42,3% do tempo HTTP médio** com RLS ativo. A leitura do vínculo foi a etapa mais cara dentro do manipulador. A execução da consulta da cor no PostgreSQL consumiu em média 0,051 ms com a política ligada e 0,051 ms com ela desligada. Não encontramos ganho consistente em desativar a política.

O [ensaio por perfil](../membership/README.md) separou a espera pela conexão, a chegada da primeira linha e a conversão de funções e permissões em [MembershipReader](../../../core/src/Decisao.Core.Api/Infrastructure/Security/MembershipReader.cs). Repetir em homologação com a distância real entre os serviços e usuários com vários papéis e lojas. Preservar a revalidação por pedido e manter a D60 restrita a cores.

## Resultados

Foram 1.080 leituras aquecidas e 360 controles por cenário. Cada célula mostra média / p50 / p95 em milissegundos. A autorização inclui a consulta do vínculo. A linha de controle é independente.

| Etapa | RLS desligado | RLS ativo |
| --- | ---: | ---: |
| HTTP completo | 2,942 / 2,194 / 7,313 | 2,536 / 2,029 / 5,645 |
| Autorização completa | 1,231 / 0,948 / 2,882 | 1,072 / 0,888 / 2,272 |
| Consulta e leitura do vínculo | 1,208 / 0,931 / 2,832 | 1,051 / 0,865 / 2,238 |
| Lote de escopo e detalhe | 0,496 / 0,341 / 1,344 | 0,445 / 0,333 / 1,000 |
| Restante do HTTP | 1,214 / 0,858 / 3,088 | 1,019 / 0,785 / 2,232 |
| Controle com SELECT 1 | 0,259 / 0,169 / 0,716 | 0,309 / 0,161 / 0,638 |

A tabela seguinte separa os tempos médios do PostgreSQL em ms por chamada. Houve um planejamento por comando no primeiro uso em cada banco e **zero novos planejamentos nos blocos aquecidos**. A primeira leitura foi medida somente com a política desligada e tem apenas três amostras. O planejamento do vínculo variou de 6,526 a 36,102 ms.

| Comando | Planejamento inicial | Execução inicial | Execução aquecida sem RLS | Execução aquecida com RLS |
| --- | ---: | ---: | ---: | ---: |
| Vínculo | 19,165 | 0,488 | 0,276 | 0,246 |
| Escopo local | 0,114 | 0,026 | 0,016 | 0,014 |
| Cor | 0,759 | 0,028 | 0,051 | 0,051 |

Com RLS ligado, sobraram em média 0,805 ms no vínculo e 0,380 ms no detalhe após descontar planejamento e execução. No controle, sobraram 0,303 ms. A diferença do vínculo merece investigação antes de alterar o SQL ou introduzir cache de permissões.

O host era compartilhado. A mediana HTTP com a política ativa aumentou em um banco e caiu em dois. A variação entre bancos e a instrumentação impedem atribuir a diferença agregada ao RLS ou comparar os tempos absolutos diretamente com os ensaios anteriores.

| Dados | HTTP p50 sem RLS (ms) | HTTP p50 com RLS (ms) |
| --- | ---: | ---: |
| [Banco 1](timing-1.jsonl) | 1,298 | 1,349 |
| [Banco 2](timing-2.jsonl) | 3,753 | 3,170 |
| [Banco 3](timing-3.jsonl) | 2,401 | 2,186 |

## Método

O ensaio mede o detalhe de cores do [piloto](../PILOT.md) em Linux x64 com dois executáveis Native AOT. O [script de publicação](build.sh) aplica [cronômetros](trace.patch) somente a uma cópia temporária do Core. O binário instrumentado é exclusivo do ensaio e expõe tempos nos cabeçalhos HTTP. O executável de controle cria duas empresas fictícias e uma cor em cada uma. O [cliente](measure.mjs) confere a resposta byte a byte e exige 404 nos acessos cruzados com os dois binários. Nenhuma credencial ou resposta é gravada nos resultados.

Em cada banco, a primeira consulta do executável instrumentado ocorre com a política desligada. Depois há seis pares de blocos em ordem alternada. Cada bloco aquece o caminho com 12 leituras e mede 60 pedidos HTTP sequenciais com conexão persistente. Só então executa cinco aquecimentos e 20 medições de controle com uma chamada adicional a `SELECT 1` via [DbSession](../../../core/src/Decisao.Core.Api/Infrastructure/Data/DbSession.cs). O tempo desse comando é medido dentro da API. As requisições de controle ficam fora das estatísticas do detalhe.

Os tempos por pedido em `reads` são expressos em milissegundos, nesta ordem.

1. Entrada no manipulador até a validação das credenciais, incluindo o JWT.
2. Carregamento do vínculo, da sessão e das permissões, incluindo acesso ao banco, pool e mapeamento.
3. Construção do contexto e exigência da permissão de leitura.
4. Conversão do ID e leitura da cor no lote que define o escopo, incluindo pool e mapeamento.
5. HTTP completo no cliente Node, incluindo leitura do corpo e descompressão quando aplicável.

A autorização soma as três primeiras parcelas em cada requisição. O restante do HTTP inclui roteamento, serialização, instrumentação e cliente. O [resumo](summary.py) calcula os percentis por pedido. Os tempos médios do PostgreSQL já estão contidos nos tempos da API.

No [PostgreSQL 18](https://www.postgresql.org/docs/18/pgstatstatements.html), cada vetor de `db` e `pingDb` contém chamadas, planejamentos, tempo total de planejamento, tempo total de execução e linhas retornadas. A coleta usa `pg_stat_statements.track_planning` ativo e zera as estatísticas apenas no banco descartável do executor. O [preparo automático](https://www.npgsql.org/doc/prepare.html) segue as [configurações do Core](../../../core/src/Decisao.Core.Api/Infrastructure/Configuration/AppSettings.cs). O tempo de planejamento por chamada divide o total por todas as chamadas, inclusive as que reutilizaram planos.

Para estimar o custo fora do planejador e executor, subtraímos da média de cada etapa os tempos médios de seus comandos. Essa diferença inclui comunicação, protocolo, pool, agendamento, conversão dos dados e trabalho do servidor fora das duas métricas. O controle com `SELECT 1` mede uma ida curta pelo mesmo caminho local. Não há medição isolada da rede física.

## Reprodução

Execute na raiz com os [pré-requisitos do piloto](../PILOT.md#reprodução-local) e GNU patch. Os comandos criam três bancos descartáveis em sequência.

```bash
set -euo pipefail
work=$(mktemp -d)
dotnet publish core/src/Decisao.Core.Api -r linux-x64 -c Release -o "$work/control"
bash bench/rls/timing/build.sh "$work/traced"
for i in 1 2 3; do
    BENCH_CONTROL=color-timing bash bench/access/saturation/run.sh \
        "$work/control/Decisao.Core.Api" "$work/traced/out/Decisao.Core.Api" shared > "$work/timing-$i.jsonl"
done
python3 bench/rls/timing/summary.py "$work"
```

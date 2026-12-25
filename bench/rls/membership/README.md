# Custo do vínculo na leitura de cores

Em 25/12/2026, o intervalo entre enviar a consulta e receber a primeira linha consumiu **86% a 95% do tempo médio do vínculo** com o pool aquecido. A conversão dos dados representou de 2,0% a 3,3% na média dos perfis. Recomendamos preservar a validação por pedido, o conjunto de permissões e as configurações atuais do pool.

O [teste de concorrência e planos](../pool/README.md) comparou a consulta de vínculo com uma consulta mínima e mediu quatro limites de pool. Ainda falta medir a espera no servidor e a latência na rede de homologação.

## Resultados com o pool aquecido

As três execuções [1](membership-1.jsonl), [2](membership-2.jsonl) e [3](membership-3.jsonl) somaram 7.776 leituras, com 864 por combinação de perfil e concorrência. Antes da primeira rodada, 32 clientes fizeram 192 pedidos por perfil. Não houve novos planejamentos do vínculo nos blocos medidos. A tabela mostra médias em milissegundos, com o mesmo peso para cada perfil. A coluna de execução SQL já está incluída no intervalo até a primeira linha.

| Clientes | Obter conexão | Até a primeira linha | Execução SQL | Materialização | Vínculo completo |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 0,008 | 0,798 | 0,207 | 0,028 | 0,853 |
| 8 | 0,006 | 1,509 | 0,372 | 0,045 | 1,581 |
| 32 | 0,343 | 2,686 | 0,537 | 0,064 | 3,126 |

A aquisição da conexão teve mediana inferior a 0,005 ms nos três níveis. O p95 passou de 0,011 ms com um cliente e 0,010 ms com oito para 2,540 ms com 32. Nesse último cenário, o p95 do vínculo foi 7,259 ms e o do pedido completo foi 27,772 ms. Os percentis de etapas distintas não são aditivos.

A diferença entre a primeira linha e o tempo SQL inclui fatores como transporte, protocolo e agendamento. O ensaio não permite atribuí-la exclusivamente à rede nem determinar o tamanho ótimo do pool.

### Efeito do perfil

Médias com um cliente, em microssegundos. O proprietário tem acesso pelo papel `owner`. O perfil com três papéis recebeu 80 códigos, dos quais 56 eram distintos.

| Perfil | Códigos recebidos | Conversão de papéis e permissões | Construção do conjunto | Materialização completa |
| --- | ---: | ---: | ---: | ---: |
| Proprietário | 0 | 6,1 | 1,8 | 13,9 |
| Vendedor | 26 | 13,3 | 4,7 | 23,7 |
| Três papéis e duas lojas | 80 | 28,4 | 10,3 | 46,8 |

### Aumento gradual da concorrência

Nas primeiras 7.776 leituras [1](ramp/membership-1.jsonl), [2](ramp/membership-2.jsonl) e [3](ramp/membership-3.jsonl), o aquecimento ocorreu apenas por bloco. Houve 78 planejamentos no primeiro bloco com oito clientes por banco, somados os três bancos, e 129 nos primeiros blocos com 32 clientes. Os blocos iniciais nesses níveis usaram, respectivamente, vendedor e usuário com três papéis. Para evitar atribuir esse custo ao perfil, usamos a segunda série para comparar perfis. A carga do host variou entre as séries.

## Método

A [medição anterior](../timing/README.md) identificou o vínculo como a etapa mais cara da autorização. Este ensaio mantém a política de cores ativa, o pool da API em 20 conexões e o acesso HTTP persistente. O [executor](../../access/saturation/run.sh) cria um PostgreSQL 18 descartável por execução. Apenas o executável de teste recebe o [patch de instrumentação](trace.patch), aplicado a uma cópia temporária da API. Esse binário devolve tempos e contagens nos cabeçalhos e serve exclusivamente ao ensaio.

No banco descartável, o [cliente](measure.mjs) ajusta o limite do plano padrão para duas lojas e três usuários. Depois cria duas empresas e três perfis na primeira. O último acumula os papéis de vendedor, técnico e estoquista, com acesso a duas lojas. Os convites são aceitos com e-mail simulado. Antes das medições, o cliente confere os dados da cor byte a byte, a quantidade de papéis e lojas e o 404 entre empresas. Após as medições, exige 401 para a sessão revogada. A API original e a instrumentada participam dessas verificações. Somente a instrumentada fornece as amostras.

Em cada banco, três rodadas alternam a ordem dos níveis de concorrência e dos perfis. Cada bloco aquece com 16, 32 ou 128 pedidos conforme a concorrência e mede 96 pedidos, divididos igualmente entre os clientes. Cada cliente aguarda a resposta antes de iniciar o próximo pedido. O cliente zera `pg_stat_statements` após o aquecimento e confere uma execução e uma linha do vínculo por pedido. O ensaio mede rajadas curtas em host compartilhado. A carga usa uma única cor por empresa e perfis homogêneos em cada bloco.

Cada vetor `reads` contém oito durações em microssegundos. As sete primeiras são consecutivas e formam o tempo do vínculo. A última cobre o pedido completo.

1. Aquisição da conexão em [DbSession](../../../core/src/Decisao.Core.Api/Infrastructure/Data/DbSession.cs), de antes de `OpenConnectionAsync` até seu retorno. Inclui eventual abertura física.
2. Preparação do comando no cliente e associação de parâmetros.
3. Início de `ExecuteReaderAsync` até o primeiro `ReadAsync` bem-sucedido em [MembershipReader](../../../core/src/Decisao.Core.Api/Infrastructure/Security/MembershipReader.cs). Inclui protocolo, transporte, trabalho do PostgreSQL, driver e agendamento.
4. Leitura dos campos escalares, validação da sessão e conversão das lojas.
5. Conversão dos vetores de papéis e permissões.
6. Construção do conjunto de permissões distintas.
7. Construção do resultado, descarte do leitor e do comando, devolução da conexão e término de `DbSession.ReadAsync`. Inclui as contagens da instrumentação.
8. HTTP completo no cliente Node, incluindo leitura da resposta.

A materialização soma as etapas 4 a 6 de cada pedido. O vetor `counts` registra papéis, códigos recebidos, permissões distintas e lojas. O vetor `db` registra chamadas, planejamentos, tempo total de planejamento e de execução em milissegundos e linhas retornadas. Os tempos do servidor se sobrepõem à espera pela primeira linha. O [resumo](summary.py) calcula os percentis a partir das amostras individuais.

## Reprodução

Execute na raiz com os [pré-requisitos do piloto](../PILOT.md#reprodução-local) e GNU patch.

```bash
set -euo pipefail
work=$(mktemp -d)
dotnet publish core/src/Decisao.Core.Api -r linux-x64 -c Release -o "$work/control"
bash bench/rls/timing/build.sh "$work/traced" membership
mkdir "$work/ramp"
for i in 1 2 3; do
    PREWARM_POOL=0 BENCH_CONTROL=membership-timing bash bench/access/saturation/run.sh \
        "$work/control/Decisao.Core.Api" "$work/traced/out/Decisao.Core.Api" shared > "$work/ramp/membership-$i.jsonl"
done
for i in 1 2 3; do
    PREWARM_POOL=1 BENCH_CONTROL=membership-timing bash bench/access/saturation/run.sh \
        "$work/control/Decisao.Core.Api" "$work/traced/out/Decisao.Core.Api" shared > "$work/membership-$i.jsonl"
done
python3 bench/rls/membership/summary.py "$work/ramp"
python3 bench/rls/membership/summary.py "$work"
```

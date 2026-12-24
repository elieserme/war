# Saturação do PostgreSQL com quatro empresas em 24/12/2026

**Recomendação**. Manter a consulta combinada nos quatro detalhes já avaliados e adiar a expansão. A economia de CPU na API veio acompanhada de maior consumo por chamada no PostgreSQL sob carga alta. O [ensaio seguinte](../roles/README.md) mediu a redução de linhas repetidas e o custo por perfil.

Nas 112 janelas, validamos 478.169 respostas HTTP 200. A versão anterior executou duas instruções SQL por requisição. A nova executou uma em todos os níveis. Os valores duplos seguem a ordem **anterior / combinada**.

- Com cota equivalente a um núcleo no banco, a consulta combinada passou de 80% de utilização com dois clientes para 96% com três. Os níveis 3, 4 e 6 vieram de uma execução separada. Com oito clientes o banco esgotou a cota em praticamente todos os períodos de 10 ms. Aumentar a concorrência a partir daí elevou a latência sem ganho de vazão. Com 48 clientes a mediana de vazão caiu 5,1% em relação à versão anterior e o p95 aumentou 16,7%.
- Com recursos compartilhados e uma thread de carga, o próprio cliente usou quase um núcleo com 20 e 48 clientes. Repetimos com duas threads. Com 48 clientes, a nova versão atingiu 2.914 req/s, 6,8% acima da anterior, e ganhou vazão nos quatro pares. O p95 subiu 5,3%. A CPU por chamada caiu 19% na API e aumentou 11% no banco.
- Sem cota explícita, o banco usou até 3,39 núcleos na mediana e a vazão ainda aumentou no último nível com duas threads. O teste não identificou um limite exclusivo do PostgreSQL nesse cenário. O pool da API limita o número de conexões e a máquina também executa o gerador de carga.

## Recursos compartilhados

| Clientes | Req/s | p95 em ms | CPU do banco em núcleos | CPU do banco em ms/req | CPU da API em ms/req | Vitórias em vazão da nova versão |
|---:|---:|---:|---:|---:|---:|---:|
| 2 | 1.177 / 1.216 | 2,85 / 2,75 | 0,72 / 0,80 | 0,608 / 0,663 | 1,100 / 0,930 | 2 de 4 |
| 8 | 1.837 / 2.176 | 7,72 / 6,39 | 1,81 / 2,26 | 0,990 / 1,031 | 1,201 / 0,974 | 3 de 4 |
| 20 | 2.437 / 2.470 | 13,71 / 14,15 | 2,37 / 2,72 | 0,984 / 1,070 | 0,889 / 0,799 | 2 de 4 |
| 48 | 2.431 / 2.566 | 33,71 / 32,48 | 2,41 / 2,72 | 0,992 / 1,070 | 0,886 / 0,777 | 2 de 4 |

## PostgreSQL com cota de um núcleo

| Clientes | Req/s | p95 em ms | CPU do banco em núcleos | CPU do banco em ms/req | CPU da API em ms/req | Vitórias em vazão da nova versão |
|---:|---:|---:|---:|---:|---:|---:|
| 2 | 1.659 / 1.659 | 2,56 / 2,43 | 0,73 / 0,80 | 0,436 / 0,480 | 0,740 / 0,635 | 2 de 4 |
| 3 | 1.174 / 1.328 | 5,27 / 5,61 | 0,96 / 0,96 | 0,822 / 0,722 | 1,323 / 0,923 | 3 de 4 |
| 4 | 1.389 / 1.357 | 7,60 / 10,49 | 0,98 / 0,97 | 0,705 / 0,717 | 1,080 / 0,875 | 2 de 4 |
| 6 | 1.352 / 1.330 | 14,27 / 16,39 | 0,98 / 0,97 | 0,726 / 0,732 | 1,066 / 0,858 | 1 de 4 |
| 8 | 1.223 / 1.196 | 18,46 / 20,38 | 0,98 / 0,99 | 0,801 / 0,826 | 1,088 / 0,870 | 1 de 4 |
| 20 | 1.196 / 1.139 | 48,53 / 54,80 | 0,97 / 0,97 | 0,802 / 0,851 | 0,976 / 0,856 | 1 de 4 |
| 48 | 1.194 / 1.133 | 71,87 / 83,89 | 0,95 / 0,97 | 0,796 / 0,854 | 1,049 / 0,933 | 1 de 4 |

## Recursos compartilhados com duas threads de carga

| Clientes | Req/s | p95 em ms | CPU do banco em núcleos | CPU do banco em ms/req | CPU da API em ms/req | Vitórias em vazão da nova versão |
|---:|---:|---:|---:|---:|---:|---:|
| 8 | 1.671 / 1.975 | 8,01 / 7,16 | 1,84 / 2,17 | 1,102 / 1,109 | 1,324 / 1,021 | 2 de 4 |
| 20 | 2.413 / 2.439 | 14,01 / 14,58 | 2,53 / 3,07 | 1,032 / 1,206 | 0,850 / 0,746 | 2 de 4 |
| 48 | 2.729 / 2.914 | 27,12 / 28,55 | 2,86 / 3,39 | 1,048 / 1,165 | 0,764 / 0,620 | 4 de 4 |

## Como foi medido

Usamos os [mesmos dois executáveis Native AOT Linux x64](../README.md#método-e-limites) no computador de oito processadores lógicos, com PostgreSQL 18.7 descartável. O modo compartilhado usa o escalonamento normal do sistema. O modo limitado impõe ao contêiner 10 ms de CPU a cada 10 ms de relógio via cgroup. Vários processos podem consumir juntos essa cota antes do fim do período e ficar suspensos até a renovação. Isso simula um limite de CPU em contêiner e pode gerar latências diferentes das de um núcleo físico dedicado.

Cada execução criou quatro empresas. Cada empresa tinha um proprietário, um vendedor e um usuário com os perfis de vendedor, técnico e estoquista. A carga alternou entre detalhes de produtos, categorias, unidades e cores. Foram oito produtos, oito categorias, oito cores e uma unidade consultada por empresa. Os dois processos usaram o mesmo banco e chaves de teste, com pool de até 20 conexões por API. Somente um recebeu carga por vez.

O [cliente Node.js](load.mjs) fez quatro pares por nível de concorrência, com a versão anterior primeiro nos pares ímpares. Cada janela teve 500 ms de aquecimento e 2,5 s de carga com HTTP persistente e gzip. Cada cliente aguardou o corpo completo antes da próxima chamada. Os 12 usuários participaram de todas as janelas. A concorrência indica requisições simultâneas, inclusive quando o mesmo usuário abriu mais de uma.

Antes da carga, o cliente comparou os corpos retornados pelas duas versões, verificou a exposição do custo de produto por perfil e esperou 404 em acessos cruzados entre empresas. Durante a carga, cada resposta descomprimida foi comparada byte a byte com a referência desse usuário. O teste também verificou no `pg_stat_statements` a contagem de instruções por versão. Os testes de revogação permanecem na [suíte do Core](../../../core/tests/Decisao.Core.Api.Tests/Features/AuthorizedDetailTests.cs).

A CPU do PostgreSQL vem de `cpu.stat` do contêiner, incluindo processos de manutenção. A CPU da API usa os tempos de usuário e sistema em `/proc`. O p95 inclui a descompressão pelo cliente. A duração SQL inclui esperas durante a execução, inclusive suspensões por cota, por isso não representa a CPU do banco. Todos os números das tabelas são medianas das quatro janelas de cada versão.

O ensaio cobre leituras de registros pequenos em memória. A API, o cliente e o banco disputam recursos na mesma máquina. Os dados não dimensionam uma loja com escritas, relatórios, latência de rede externa ou um conjunto de dados maior.

## Reprodução

O [script](run.sh) usa Bash, Linux com cgroup v2, Podman, Node.js 26, Python 3, OpenSSL, curl e o cliente PostgreSQL. Informe os caminhos absolutos dos executáveis nos respectivos diretórios publicados, com as bibliotecas nativas. Execute na raiz e redirecione a saída para arquivos novos. Cada comando inicia e remove seu próprio contêiner e usa somente dados sintéticos.

```bash
runner=bench/access/saturation/run.sh
"$runner" "$before" "$after" limited > limited.jsonl
"$runner" "$before" "$after" shared > shared.jsonl
BENCH_LEVELS=3,4,6 "$runner" "$before" "$after" limited > limited-mid.jsonl
BENCH_THREADS=2 BENCH_LEVELS=8,20,48 "$runner" "$before" "$after" shared > dual.jsonl
```

Resultados brutos por janela em [recursos compartilhados](shared.jsonl), [cota de CPU](limited.jsonl), [níveis intermediários](limited-mid.jsonl) e [duas threads de carga](dual.jsonl). O campo `counts` apresenta o número de chamadas por usuário em grupos de três por empresa, na ordem proprietário, vendedor e usuário com três perfis. O campo `throttled` conta os períodos em que o contêiner esgotou sua cota de CPU.

# Vendas do Core em 23/12/2026

Comparamos o commit `e8d3dffe` com a versão que consulta preços e formas de pagamento em lote,
reutiliza os dados dos produtos validados na mesma transação e agrupa as gravações dos registros
filhos em lotes de até 128 comandos.

## Como medir

Use duas instâncias locais descartáveis do Core em Release (.NET 11 JIT), uma por versão,
e dois bancos vazios no mesmo PostgreSQL 18. Em cada banco, aplique as migrations pelo console
do Core, configure [o acesso local](../../core/docker/local-access.sql) e crie a extensão
`pg_stat_statements` com o módulo previamente carregado em `shared_preload_libraries`.
Use `core_app` nas APIs e configure o acesso do `psql` por ambiente com permissão de ler
as estatísticas. Mantenha os bancos sem outras requisições durante a medição.

A partir da raiz, com as APIs nas portas 18367 e 18368 e o PostgreSQL na porta 38781, execute

```sh
python3 bench/sales/run.py --port 18367 --pgport 38781 --database original --compare revised 18368
for db in original revised; do
    psql -X -h 127.0.0.1 -p 38781 -d "$db" -f bench/sales/verify.sql
done
```

O [script](run.py) cadastra 500 produtos com 1.000 unidades cada, preço de R$ 10 e custo
de R$ 4. Um cliente HTTP local por API envia `POST /v1/sales-orders` com produtos distintos,
uma unidade por linha, conclusão imediata e pagamento em dinheiro. Para cada tamanho são cinco
vendas de aquecimento e 20 medidas por versão. A ordem alterna entre AB e BA. O tempo inclui a
leitura integral da resposta. O p50 é a mediana e o p95 é o 19º tempo em ordem crescente.

A coluna SQL conta comandos de primeiro nível por venda segundo `pg_stat_statements`.
Um lote de 128 comandos continua contando como 128 execuções SQL. As colunas `prices` e
`stock` no JSON identificam consultas específicas pelo texto SQL e devem ser revistas
quando essas consultas mudarem. A segunda mede a leitura de atributos dos produtos para estoque.

## Resultados da rodada pareada

| Itens | SQL antes → depois | p50 em ms antes → depois | Variação p50 | p95 em ms antes → depois |
|---:|---:|---:|---:|---:|
| 1 | 42 → 39 | 38,6 → 39,4 | +2,0% | 49,7 → 46,9 |
| 10 | 87 → 75 | 83,0 → 64,7 | −22,1% | 110,3 → 84,5 |
| 50 | 287 → 235 | 309,2 → 209,9 | −32,1% | 430,3 → 245,8 |
| 100 | 537 → 435 | 370,0 → 416,2 | +12,5% | 683,9 → 505,4 |
| 500 | 2.537 → 2.035 | 1.663,7 → 1.107,7 | −33,4% | 1.826,0 → 1.380,9 |

Nos [dados pareados](../results/sales-2026-12-23/paired.jsonl), a consulta de preços passou
de uma por item para uma por pedido. A leitura dos atributos de estoque caiu de três para uma.
O teste em dinheiro usa uma única forma de pagamento e não mede o ganho com pagamentos divididos.

A [conferência final](verify.sql) encontrou em cada banco 125 vendas concluídas, R$ 165.250
em vendas, R$ 66.100 em custo, 125 créditos somando R$ 165.250, 483.475 unidades nos 500 saldos
e 125 registros de auditoria de venda. Esses totais incluem os aquecimentos.

O piloto executou as versões [original](../results/sales-2026-12-23/pilot-original.jsonl) e
[revisada](../results/sales-2026-12-23/pilot-revised.jsonl) separadamente. Com 500 itens,
a mediana caiu de 1.212 para 1.047 ms, mas o p95 subiu de 1.280 para 3.377 ms.
A variação entre rodadas, a amostra pequena e o uso de um cliente local limitam as conclusões.
Vale repetir com Native AOT e caixas concorrentes, principalmente para entender a regressão
da mediana com 100 itens.

## Perfil da primeira rodada

No banco revisado, incluindo a preparação, o PostgreSQL acumulou 11,35 s inserindo movimentos
de estoque, 11,26 s inserindo itens de venda e 11,12 s atualizando esses itens. Houve 16.525
inserções e outras 16.525 atualizações de itens.

## Segunda rodada com gravação única de itens

A [segunda comparação pareada](../results/sales-2026-12-23/insert-once.jsonl) usa a versão
otimizada da primeira rodada como referência (`before`). A versão `after` mantém a criação
do pedido e dos pagamentos e adia a inserção dos itens até que a movimentação de estoque
determine o custo. Tudo ocorre na mesma transação. Rascunhos e pedidos confirmados continuam
com seus itens persistidos antes da conclusão.

O procedimento é o mesmo da primeira rodada, com dois bancos novos. Compare as versões dentro
de cada rodada, pois a latência da referência variou entre as execuções.

| Itens | UPDATE de itens antes → depois | p50 em ms antes → depois | Variação p50 | p95 em ms antes → depois | Pares com redução |
|---:|---:|---:|---:|---:|---:|
| 1 | 1 → 0 | 77,0 → 78,8 | +2,3% | 114,3 → 140,6 | 9/20 |
| 10 | 10 → 0 | 80,5 → 68,3 | −15,2% | 141,6 → 104,4 | 15/20 |
| 50 | 50 → 0 | 193,6 → 132,9 | −31,3% | 301,5 → 229,0 | 20/20 |
| 100 | 100 → 0 | 450,1 → 286,1 | −36,4% | 561,8 → 494,2 | 19/20 |
| 500 | 500 → 0 | 1.855,6 → 1.267,3 | −31,7% | 2.458,2 → 1.735,8 | 19/20 |

O PostgreSQL registrou uma inserção por item nas duas versões. A versão nova eliminou todas
as atualizações de itens nessas vendas. Os totais de vendas, custo, recebimentos e estoque
coincidiram com os da primeira rodada. A consulta adicional em [verify.sql](verify.sql)
conferiu os 16.525 itens de cada banco com as revisões de criação das vendas concluídas.
Todos os IDs e custos unitários coincidiram.

### Repetição com um item

Para investigar o aumento de latência em pedidos de um item, repetimos o teste com bancos
novos e os mesmos binários JIT. Para reproduzir, acrescente `--size 1 --samples 150` ao
comando e ajuste os nomes dos bancos para `one_before` e `one_after`.

Na [repetição](../results/sales-2026-12-23/insert-once-single.jsonl), a versão nova foi
mais rápida em 111 dos 150 pares. A mediana caiu de 33,386 para 30,412 ms (−8,9%) e o p95
de 46,729 para 41,750 ms (−10,7%). Os 155 itens por banco, contando o aquecimento, coincidiram
com a auditoria. A piora inicial não se repetiu. A latência absoluta variou bastante entre
as rodadas, por isso ainda é necessário avaliar caixas concorrentes no binário Native AOT.

## Terceira rodada com estoque em Native AOT

Nesta rodada as duas APIs usaram .NET 11 Native AOT em Linux x64. A referência já grava os
itens da venda com o custo definitivo. Ela envia um lote Npgsql com uma inserção por movimento
e uma atualização por saldo. A primeira candidata desta rodada usa `unnest` para inserir todos os movimentos e
atualizar os saldos em dois comandos SQL por chamada de `MoveLinesAsync`. O serviço mantém a
ordem de bloqueio e o cálculo linha a linha. Para um produto repetido, registra o saldo após
cada movimento e persiste o último saldo do produto.

Para reproduzir, publique cada versão em Release com Native AOT. Repita o procedimento inicial
com as portas indicadas e quatro bancos dedicados. Reinicie as duas APIs apontando para os
bancos correspondentes antes do segundo comando. Use o provedor simulado de e-mail e dê ao
usuário local do `psql` permissão de ler o convite sintético em `email_outbox` no teste de dois
caixas. Execute na raiz do projeto.

```sh
python3 bench/sales/run.py --port 18367 --pgport 38781 --database before --compare after 18368
# Reinicie as APIs com os bancos two_before e two_after.
python3 bench/sales/run.py --port 18367 --pgport 38781 --database two_before --compare two_after 18368 --registers 2
for db in before after two_before two_after; do
    psql -X -h 127.0.0.1 -p 38781 -d "$db" -f bench/sales/verify.sql
done
```

Cada operador tem conexão HTTP, autenticação e sessão de caixa próprias na mesma loja. Os dois
vendem simultaneamente os mesmos produtos do mesmo depósito. O cliente espera as duas respostas
antes de iniciar o próximo par. Cada versão recebe cinco rodadas de aquecimento e 20 medidas
por tamanho. Com dois caixas, o p50 e o p95 usam as 40 requisições individuais. A vazão agregada
divide a quantidade de vendas pelo tempo das rodadas daquela versão, incluindo a espera pelo
caixa mais lento. Os campos `movements` e `balances` contam execuções SQL por venda.

As amostras de [um caixa](../results/sales-2026-12-23/stock-native.jsonl) e
[dois caixas](../results/sales-2026-12-23/stock-native-two.jsonl) estão na ordem de execução.
As colunas com setas mostram a referência e essa primeira candidata. A versão final está na seção seguinte.

| Caixas | Itens | p50 (ms) | Variação p50 | p95 (ms) | Vendas/s |
|---:|---:|---:|---:|---:|---:|
| 1 | 1 | 25,27 → 26,60 | +5,3% | 28,87 → 32,90 | 39,72 → 36,22 |
| 1 | 10 | 50,05 → 53,10 | +6,1% | 72,03 → 77,17 | 18,40 → 18,00 |
| 1 | 50 | 139,79 → 123,09 | -11,9% | 168,99 → 133,78 | 7,02 → 8,32 |
| 1 | 100 | 234,51 → 218,81 | -6,7% | 273,38 → 254,28 | 4,26 → 4,65 |
| 1 | 500 | 948,85 → 808,62 | -14,8% | 1183,30 → 1307,31 | 1,01 → 1,13 |
| 2 | 1 | 48,38 → 48,20 | -0,4% | 87,45 → 77,55 | 28,85 → 29,27 |
| 2 | 10 | 89,17 → 76,12 | -14,6% | 124,57 → 132,05 | 18,01 → 18,84 |
| 2 | 50 | 236,03 → 193,01 | -18,2% | 367,42 → 316,07 | 6,22 → 7,59 |
| 2 | 100 | 413,07 → 335,22 | -18,8% | 664,92 → 514,90 | 3,71 → 4,63 |
| 2 | 500 | 1671,26 → 1500,47 | -10,2% | 2714,67 → 2458,84 | 0,90 → 1,01 |

Com 500 produtos diferentes, as gravações de estoque caíram de 1.000 execuções SQL para duas.
As 500 inserções de itens de venda continuam separadas no PostgreSQL. A mediana melhorou com
50, 100 e 500 itens nos dois cenários. O p95 subiu com um caixa e 500 itens e com dois caixas
e 10 itens. A variação de latência em uma máquina local e a amostra de 20 rodadas limitam
a precisão desses percentis.

Por versão, a execução com um caixa concluiu 125 vendas e a de dois caixas concluiu 250,
incluindo aquecimentos. Os dois caixas juntos registraram R$ 330.500 em vendas e o mesmo valor
em recebimentos, com R$ 132.200 de custo e 466.950 unidades restantes. A consulta de conferência
recalculou os saldos intermediários de 16.525 movimentos com um caixa e 33.050 com dois.
Não houve divergências nesses saldos, nos custos dos movimentos ou nos itens de auditoria.


### Escolha do limite e validação da versão final

Na [repetição com 120 amostras por tamanho](../results/sales-2026-12-23/stock-native-small.jsonl)
com um caixa e bancos novos (`--size 1 --size 10 --samples 120`), a mediana de um item passou de
27,43 para 27,25 ms. Com 10 itens, subiu de 47,62 para 55,63 ms (+16,8%) e o p95 de 83,87
para 111,68 ms. A primeira candidata foi mais lenta na mediana de cada grupo de 20 pares
com 10 itens.

A versão final mantém os comandos individuais no mesmo lote Npgsql até 10 movimentos por
chamada e usa as duas operações com `unnest` acima disso. O limite é uma escolha conservadora
com base no cenário de 10 itens. A quantidade de movimentos considera somente produtos com
controle de estoque e inclui repetições do mesmo produto.

Para comparar o binário final com a mesma referência Native AOT, usamos bancos novos e os
comandos abaixo, reiniciando as APIs com o par de bancos indicado para cada cenário.

```sh
python3 bench/sales/run.py --port 18367 --pgport 38781 --database final_before --compare final_after 18368 --size 1 --size 10 --size 11 --size 50 --samples 100
python3 bench/sales/run.py --port 18367 --pgport 38781 --database concurrent_before --compare concurrent_after 18368 --registers 2 --size 1 --size 10 --size 11 --size 50 --size 100 --size 500
```

Os resultados finais incluem [100 vendas por tamanho com um caixa](../results/sales-2026-12-23/stock-final.jsonl)
e [40 vendas por tamanho com dois caixas](../results/sales-2026-12-23/stock-final-two.jsonl) em cada versão.

| Caixas | Itens | p50 (ms) | Variação p50 | p95 (ms) | Vendas/s |
|---:|---:|---:|---:|---:|---:|
| 1 | 1 | 31,74 → 35,34 | +11,3% | 38,83 → 43,35 | 31,94 → 27,88 |
| 1 | 10 | 55,17 → 60,65 | +9,9% | 65,24 → 71,96 | 18,58 → 16,45 |
| 1 | 11 | 58,02 → 56,52 | -2,6% | 62,61 → 60,83 | 18,08 → 17,74 |
| 1 | 50 | 146,74 → 135,52 | -7,7% | 166,02 → 150,26 | 6,77 → 7,40 |
| 2 | 1 | 35,36 → 34,82 | -1,5% | 56,25 → 56,04 | 38,23 → 38,72 |
| 2 | 10 | 68,44 → 68,02 | -0,6% | 90,72 → 98,23 | 23,22 → 21,47 |
| 2 | 11 | 63,78 → 68,83 | +7,9% | 88,92 → 96,88 | 23,44 → 21,32 |
| 2 | 50 | 218,65 → 205,27 | -6,1% | 422,09 → 394,37 | 7,05 → 6,80 |
| 2 | 100 | 361,32 → 274,16 | -24,1% | 491,62 → 419,21 | 4,44 → 5,64 |
| 2 | 500 | 1915,29 → 1569,81 | -18,0% | 3725,66 → 2620,90 | 0,80 → 0,95 |

A contagem SQL confirmou 10 inserções de movimentos e 10 atualizações de saldo com 10 itens,
e uma de cada com 11, 50, 100 e 500 itens. Com dois caixas e 100 itens a vazão cresceu 27,0%.
Com 500 itens a mediana caiu 18,0% e o p95 caiu 29,7%. Houve variação em cestas menores.
Com 11 itens e dois caixas, a mediana aumentou 7,9%. Com 50 itens, a mediana caiu e a vazão
também caiu. Mesmo com os comandos individuais, as vendas de 1 e 10 itens com um caixa
demoraram mais nesta execução com bancos separados.

Cada versão concluiu 420 vendas com um caixa e 300 com dois, incluindo os aquecimentos.
A conferência das duas execuções identificou 7.560 e 33.600 movimentos respectivamente, com
os mesmos totais nas duas versões e nenhuma divergência de custo, saldo intermediário ou
item de auditoria.

### Controle com banco e caixa compartilhados

Para reduzir o efeito das diferenças entre bancos, aponte os dois executáveis para o mesmo
banco descartável vazio. O [teste de controle](shared.py) usa a mesma empresa, operador,
sessão de caixa e produtos. Cada API autentica o usuário separadamente. A ordem alterna
a cada par e as vendas são sequenciais. O teste usa cinco aquecimentos e 100 medições por
tamanho em cada versão. Não separa os contadores SQL, que são compartilhados nessa execução.

```sh
python3 -B bench/sales/shared.py --port 18367 --compare-port 18368
```

Nos [dados do controle](../results/sales-2026-12-23/stock-shared.jsonl), as medianas com 1,
10 e 11 itens ficaram próximas. A piora observada com 1 e 10 itens em bancos separados
não se reproduziu aqui. Com 50 itens, a mediana caiu 11,0%. As 840 vendas somaram R$ 151.200
e os 15.120 movimentos e itens de auditoria foram conferidos sem divergências.

| Itens | p50 em ms antes → depois | p95 em ms antes → depois |
|---:|---:|---:|
| 1 | 36,306 → 35,891 | 48,107 → 46,464 |
| 10 | 72,796 → 72,947 | 85,336 → 88,578 |
| 11 | 70,741 → 70,719 | 86,375 → 88,431 |
| 50 | 154,267 → 137,228 | 176,335 → 155,921 |

O ganho mais consistente ocorreu nos pedidos maiores. Os dados não estabelecem o limite
ótimo para todas as cargas. Vale testar uma distribuição realista de tamanhos e quantidade
de caixas antes de extrapolar estes resultados locais para produção.

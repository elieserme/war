# Vendas, estoque e concorrência no Core em 24/12/2026

## Decisão

A [migração 0003](../../../core/src/Decisao.Core.Api/Migrations/0003_LiveParentChecks.sql) incorpora as quatro consultas fixas do [ensaio isolado](#planejamento-e-custo-dos-gatilhos) e acrescenta o filtro explícito de tenant em todos os caminhos. A cópia experimental preserva a versão avaliada antes da migração.

1. Reservar o número comercial após validar a venda. Uma solicitação com produto inválido pode falhar sem esperar o número de outro caixa.
2. Filtrar saldos existentes antes de inserir. Manter a proteção contra conflitos e a ordem de bloqueio por depósito e produto.
3. Considerar o índice parcial de estornos em bases com poucos estornos e muitas escritas, após medir a distribuição real.
4. Manter o lote Npgsql de itens e o UPDATE de saldos atuais. As variantes estudadas não trouxeram redução consistente na latência.

## Migração 0003 em Native AOT

As [quatro rodadas](#reprodução-da-migração-0003) com PostgreSQL 18.7 e .NET 11 Linux x64 alternaram o estado do DbUp na ordem [0002](release-0.jsonl), [0003](release-1.jsonl), [0003](release-2.jsonl), [0002](release-3.jsonl). Os dois executáveis usam a mesma lógica de numeração e saldos. A versão 0003 inclui os filtros de tenant e de empresa. Foram 1.680 vendas e 43.260 itens com o aquecimento. Em cada banco, a sequência foi de 1 a 420 sem lacunas. Caixa, totais, saldos, movimentos e custos auditados conferiram. A verificação dos quatro vínculos inativos passou em todas as rodadas.

| Itens | Caixas | Amostras por versão | 0002 (vendas/s) | 0003 (vendas/s) | Variação | p50 em ms | p95 em ms |
|---|---:|---:|---:|---:|---:|---:|---:|
| 1 | 1 | 120 | 30,599 | 33,577 | +9,7% | 30,58 → 30,26 | 43,33 → 36,89 |
| 1 | 4 | 480 | 30,525 | 31,612 | +3,6% | 84,34 → 80,58 | 136,78 → 130,00 |
| 100 | 1 | 36 | 3,282 | 4,192 | +27,7% | 304,23 → 240,85 | 338,70 → 276,80 |
| 100 | 4 | 144 | 3,238 | 4,087 | +26,2% | 767,16 → 609,75 | 1.255,78 → 999,46 |

O ganho foi mais consistente com 100 itens. Com quatro caixas, a execução SQL média das inserções de itens e movimentos caiu de 221,95 para 155,96 ms por venda. Com um caixa e um item, a versão 0002 variou entre 28,60 e 32,90 vendas/s e a 0003 entre 32,88 e 34,30. A mediana mudou pouco. As taxas locais não estimam a capacidade em produção.

As seções seguintes preservam os experimentos anteriores à migração.

## Resultados em Native AOT

A [primeira rodada](native-0.jsonl) e a [segunda em ordem inversa](native-1.jsonl) usaram .NET 11, Linux x64 e PostgreSQL 18.7. Cada uma completou 843 vendas, numeradas de 1 a 843, com 62.799 itens e sem divergências em caixa, estoque e auditoria. Os totais incluem aquecimento. A tabela reúne as amostras medidas das duas rodadas por versão. As vazões são médias harmônicas das duas taxas com o mesmo número de vendas. A coluna central isola a mudança na numeração. A versão final inclui também a filtragem dos saldos.

| Caixas | Itens | Amostras | Vendas/s antes | Só numeração | Final | p50 antes → final (ms) | p95 antes → final (ms) |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 1 | 32 | 46,23 | 44,01 | 43,88 | 21,01 → 22,07 | 27,40 → 30,98 |
| 2 | 1 | 64 | 39,92 | 41,45 | 40,61 | 33,84 → 35,96 | 58,23 → 65,63 |
| 4 | 1 | 128 | 37,27 | 38,41 | 38,11 | 66,35 → 62,11 | 109,82 → 107,31 |
| 1 | 100 | 32 | 4,50 | 4,41 | 4,54 | 211,92 → 215,97 | 262,69 → 265,93 |
| 2 | 100 | 64 | 4,09 | 4,18 | 4,15 | 363,34 → 382,21 | 510,28 → 513,37 |
| 4 | 100 | 128 | 3,81 | 3,75 | 3,86 | 649,78 → 655,83 | 1.070,62 → 1.057,89 |
| 1 | 500 | 24 | 0,81 | 0,80 | 0,82 | 1.230,10 → 1.199,99 | 1.282,64 → 1.270,48 |

Com um caixa e um item, a vazão caiu nas duas rodadas, 5,1% no agregado. A amostra ampliada abaixo voltou a mostrar queda com um caixa. Com quatro caixas e um item, a mediana melhorou 6,4%. A mudança de numeração isolada não melhorou a vazão de forma consistente. Ela evita a espera por uma sequência em vendas rejeitadas na validação.

A preparação de saldos existentes para 500 itens caiu de 27,10 para 5,11 ms por venda, com redução de 2,4% na mediana HTTP. Com quatro caixas e 100 itens caiu de 5,87 para 2,07 ms, mas a numeração ainda consumiu 381,50 ms por venda somando os dois comandos, incluindo esperas. As 4.360 amostras de espera por bloqueios nas duas rodadas apontaram para a numeração. A coleta agrupa as versões e chaves. O diagnóstico abaixo separa as duas chaves e o tempo até o commit.

Nos 63.299 movimentos sintéticos de cada rodada, não houve estornos reais. Ao simular 0%, 1%, 10% e 50% de referências, os índices completos e parciais ocuparam respectivamente 456/8, 480/48, 720/328 e 1.776/1.560 KiB. O Core consulta o estorno de estoque por igualdade. Manter o índice atual até conferir a distribuição real e eventuais consultas externas por valores nulos.

## Vendas pequenas e contenção por sequência

As quatro rodadas de um item ([1](small-0.jsonl), [2](small-1.jsonl), [3](small-2.jsonl) e [4](small-3.jsonl)) completaram 3.996 vendas incluindo o aquecimento. A tabela compara as versões na mesma execução. A carga do host variou desde o ensaio anterior. Não comparar taxas absolutas entre os ensaios.

| Caixas | Amostras por versão | Antes (vendas/s) | Só numeração | Final | Variação final | p50 antes → final (ms) | p95 antes → final (ms) |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 576 | 30,44 | 30,60 | 29,34 | −3,62% | 31,58 → 33,25 | 43,34 → 47,76 |
| 2 | 288 | 27,57 | 28,02 | 27,58 | +0,02% | 54,17 → 54,81 | 81,17 → 83,70 |
| 4 | 384 | 28,16 | 28,89 | 29,03 | +3,10% | 85,86 → 85,72 | 146,58 → 142,51 |

A versão final teve menor vazão com um caixa nas quatro rodadas e foi mais rápida em 21 dos 48 blocos pareados. Com quatro caixas, ganhou nas quatro rodadas e em 35 blocos. Com dois, ganhou em 24 blocos. A execução SQL média da preparação de saldo com um caixa passou de 0,186 para 0,211 ms. A diferença explica pouco da variação total. A métrica não inclui planejamento. As versões usam processos e portas fixos, e a inicial prepara a loja. Antes de criar uma exceção para um saldo, medir o planejamento e alternar os processos que fazem a preparação.

### Onde os caixas esperam

O [primeiro diagnóstico](probe-1.jsonl) e a [repetição](probe-3.jsonl) somaram 756 vendas e 27.090 itens incluindo aquecimento. Cada amostra medida teve exatamente uma atualização de cada chave na mesma transação. Os valores são médias em milissegundos.

| Itens | Caixas | Amostras | Atualização do pedido | Pedido até commit | Atualização do título | Título até commit |
|---:|---:|---:|---:|---:|---:|---:|
| 1 | 1 | 64 | 0,18 | 21,98 | 0,17 | 12,50 |
| 1 | 2 | 128 | 12,87 | 26,67 | 0,18 | 14,68 |
| 1 | 4 | 256 | 42,70 | 27,79 | 0,18 | 15,48 |
| 100 | 1 | 32 | 0,24 | 284,14 | 0,17 | 151,07 |
| 100 | 2 | 64 | 151,84 | 299,25 | 0,16 | 157,64 |
| 100 | 4 | 128 | 458,67 | 297,42 | 0,18 | 154,76 |

A contenção aparece na sequência comercial. Quando a venda atinge o título, já passou pela disputa do pedido. O ensaio não inclui outros fluxos disputando o título financeiro. Com quatro caixas e 100 itens, a inserção dos itens consumiu em média 134,35 ms de execução SQL por venda e a inserção dos movimentos, 85,74 ms. Ambas ocorrem enquanto o pedido mantém o bloqueio. Priorizar a decomposição do custo por linha das inserções, incluindo verificações de escopo e auditoria. O ensaio inicial de agrupamento não demonstrou ganho consistente. Preservar a ordem de bloqueios, o rollback e os números sem lacunas.

As seis execuções validaram 4.752 vendas e 31.086 itens. Cada base começou no número 1 e terminou com tantos números distintos quanto vendas, sem lacunas. Totais, pagamentos, saldos, movimentos e custos auditados conferiram. A [reprodução](#vendas-pequenas-e-diagnóstico-por-sequência) usa bases descartáveis.

## Planejamento e custo dos gatilhos

As 14 rodadas em Native AOT e PostgreSQL 18.7 concluíram 7.048 vendas e 50.806 itens, incluindo aquecimento. Os resultados conferiram com a numeração sem lacunas, totais, recebimentos, saldos, movimentos e custos auditados. Os testes usaram a mesma loja sintética e os mesmos produtos em cada banco novo. Os [comandos de reprodução](#reprodução-do-planejamento-dos-gatilhos-e-das-referências-ativas) geram os dados e o resumo.

**Planejamento.** Em seis rodadas com um caixa e um item, cada versão preparou a loja duas vezes e ocupou cada porta duas vezes. Foram 864 amostras por versão. A versão inicial processou 29,77 vendas/s, a que mudou apenas a numeração 30,69 e a final 30,25. O p50 passou de 31,39 para 32,44 ms e o p95 de 50,07 para 42,88 ms entre a inicial e a final. A queda de vazão anterior não se repetiu. O planejamento médio dos comandos de primeiro nível passou de 0,215 para 0,245 ms por venda. Para preparar saldos, passou de 0,002 para 0,011 ms. O volume medido não justifica criar uma condição especial para um único saldo. Essas medições não isolam a causa da variação entre rodadas.

**Tempo de inserção.** Nas duas coletas de planos ([1](triggers-0.jsonl) e [2](triggers-1.jsonl)), cada venda medida gravou 100 itens e 100 movimentos. A tabela mostra ms por venda, média de 16 vendas após o aquecimento.

| Tabela | Inserção total | Referências ativas | Auditoria | Chaves estrangeiras | Escopo | Demais custos |
|---|---:|---:|---:|---:|---:|---:|
| Itens | 100,34 | 51,36 | 19,96 | 17,58 | 4,28 | 7,16 |
| Movimentos | 73,51 | 39,26 | 10,60 | 16,54 | 2,68 | 4,44 |

As referências ativas consumiram 52% do tempo combinado das inserções. Para cada item e movimento, a função original converte a linha em JSONB e monta SQL dinâmico duas vezes. A [candidata](fixed-parents.sql) usa os campos UUID diretamente e permite reutilizar os planos para produto e pedido nos itens e produto e depósito nos movimentos. Mantém empresa, exclusão lógica, bloqueio `FOR KEY SHARE`, erro `23503` e o caminho genérico para os demais vínculos. A auditoria continua ativa.

**Comparação sem coleta de planos.** As [duas rodadas alternadas](parents-0.jsonl) [em ordem inversa](parents-1.jsonl) usaram o mesmo processo da API final. Nas quatro rodadas de controle para um item, cada banco manteve a mesma função após o aquecimento ([1](steady-0.jsonl), [2](steady-1.jsonl), [3](steady-2.jsonl), [4](steady-3.jsonl)).

| Método | Itens | Caixas | Amostras por versão | Original (vendas/s) | Fixa (vendas/s) | Variação | p95 original → fixa (ms) |
|---|---:|---:|---:|---:|---:|---:|---:|
| Alternado | 100 | 1 | 36 | 2,982 | 3,830 | +28,4% | 403,98 → 292,11 |
| Alternado | 100 | 4 | 144 | 3,053 | 3,884 | +27,2% | 1.336,12 → 1.062,71 |
| Alternado | 1 | 1 | 96 | 32,591 | 31,548 | −3,2% | 40,90 → 40,35 |
| Alternado | 1 | 4 | 384 | 30,746 | 30,388 | −1,2% | 134,73 → 139,70 |
| Função estável | 1 | 1 | 288 | 30,648 | 33,167 | +8,2% | 44,60 → 37,88 |
| Função estável | 1 | 4 | 1.152 | 30,294 | 31,152 | +2,8% | 136,56 → 134,00 |

Em vendas pequenas a direção mudou conforme o método. A troca frequente da função pode invalidar planos. O controle também é sensível à carga entre rodadas. Evitar prometer ganho para um item. Em vendas de 100 itens e quatro caixas, a execução SQL das duas inserções caiu de 237,24 para 164,75 ms por venda, reduzindo o trabalho enquanto a sequência comercial permanece bloqueada.

Os [testes de referência inativa](check-parents.sql) confirmaram que as duas versões recusam os quatro vínculos com o mesmo erro e mensagem. Os testes criam referências excluídas em transações revertidas. A [suíte de referências ativas](../../../core/tests/Decisao.Core.Api.Tests/Features/LiveParentTests.cs) testa a versão incorporada ao Core.

## Experimento inicial em JIT

O [gerador](build.py) copia o código da API para um diretório temporário e insere duas opções somente nessa cópia. O ensaio usou o Core da árvore de trabalho após a migração 0002, Linux x64, .NET 11 Release JIT e PostgreSQL 18.7. As APIs compartilham um banco descartável, chaves JWT temporárias, uma loja e um depósito. Jobs e consultas externas desligados, armazenamento em memória e e-mail simulado. Aumentamos o limite do plano sintético para quatro usuários no contêiner.

| Variante | Alteração no experimento |
|---|---|
| `base` | Versão anterior às duas mudanças. Cada item usa um comando em um lote Npgsql de até 128 comandos. |
| `items` | Até 64 linhas por `INSERT … VALUES` parametrizado em `sales_order_item`. Um único item mantém o caminho atual. |
| `balances` | Antes de inserir saldos, filtra os pares produto e depósito já existentes com `NOT EXISTS`. Resolve o escopo por subconsultas escalares. Mantém `ON CONFLICT` e a ordem de `FOR UPDATE`. |
| `combined` | As duas mudanças juntas. |

O [cliente](measure.py) cria 500 produtos, com estoque inicial de mil unidades por produto. Conclui as vendas à vista, alternando a ordem das variantes por bloco. São três rodadas de aquecimento e quatro blocos medidos por cenário. As transações preservam a auditoria e os mesmos controles de acesso. O cliente verifica identificadores únicos, sessão, totais por caixa, painel e estoque. O [SQL de conferência](../verify.sql) cruza itens e custos com revisões e verifica os saldos intermediários dos movimentos.

O p50 é a mediana e o p95 usa a posição `ceil(0,95 × n)` dos tempos HTTP individuais. A vazão inclui o tempo até a última resposta de cada grupo de caixas. As estatísticas por venda vêm dos comandos de primeiro nível de `core_app` no `pg_stat_statements`. Em `sql`, cada trio contém chamadas, milissegundos de execução e bytes de WAL por venda. As fases são inserção de itens (`items`), criação de saldos ausentes (`ensure`), bloqueio de saldos (`lock`), atualização (`update`), movimentos (`move`), numeração (`number`) e demais comandos (`other`). O tempo SQL inclui as esperas do comando. As chamadas SQL de um lote não representam necessariamente viagens de rede individuais.

## Caixas simultâneos

Na [rodada concorrente](concurrent.jsonl), cada caixa tem usuário, conexão e sessão próprios. Todos vendem os mesmos produtos. Para cada cenário são 16 grupos medidos por variante. A carga é fechada, com a próxima rodada iniciada depois que o último caixa recebe a resposta. A comparação com um caixa nesta tabela usa o mesmo ensaio com monitoramento.

| Itens | Caixas | p50 atual → combinado (ms) | p95 atual → combinado (ms) | Vendas/s atual → combinado | Numeração atual (ms/venda) |
|---:|---:|---:|---:|---:|---:|
| 1 | 1 | 53,98 → 62,72 | 110,10 → 85,52 | 16,61 → 15,11 | 1,58 |
| 100 | 1 | 365,23 → 369,67 | 419,89 → 460,31 | 2,71 → 2,67 | 0,94 |
| 1 | 2 | 71,12 → 67,44 | 148,65 → 111,76 | 18,63 → 22,73 | 24,51 |
| 100 | 2 | 486,83 → 476,58 | 718,55 → 780,14 | 3,09 → 3,15 | 163,20 |
| 1 | 4 | 111,50 → 118,24 | 201,29 → 211,20 | 22,07 → 21,17 | 65,38 |
| 100 | 4 | 1000,07 → 886,89 | 1711,21 → 1564,84 | 2,54 → 2,73 | 584,00 |

Foram 532 vendas e 26.866 itens, sem divergências. O [monitor](waits.sql) amostrou sessões da API que aguardavam locks a cada 50 ms, inclusive no aquecimento. As 2.123 observações foram de comandos sobre `document_sequence`, sendo 1.232 de `transactionid` e 891 de `tuple`. Uma única espera pode aparecer em várias amostras. Essa contagem não representa incidentes independentes nem separa as chaves de numeração.

Na versão inicial, o pedido solicitava número antes de validar cliente, loja, depósito e itens. O [método de numeração](../../../core/src/Decisao.Core.Api/Infrastructure/Data/DbWriteTx.cs#L46) incrementa uma linha na mesma transação. A venda também pode numerar o [título financeiro](../../../core/src/Decisao.Core.Api/Features/Finance/CreateTitle.cs#L41). A [nova ordem](../../../core/src/Decisao.Core.Api/Features/Sales/Validation/OrderHooks.cs) preserva os números já atribuídos, a numeração fiscal e o rollback. Os [testes de venda](../../../core/tests/Decisao.Core.Api.Tests/Features/SaleBatchTests.cs) cobrem a sequência bloqueada, o rollback e a repetição offline.

Mesmo com quatro caixas, a vazão da venda de 100 itens ficou próxima da de um caixa. Aumentar o número de conexões ou o limite de escritas por tenant não resolve por si só a disputa pela mesma linha. Os tempos são locais e sensíveis à carga do host. Revalidar com múltiplas réplicas, caixas de lojas distintas e produtos diferentes antes de extrapolar para produção.

## Itens e preparação de saldos

A [rodada com um caixa](single.jsonl) usa 20 requisições medidas por tamanho e variante, exceto 500 itens, com 12. Nesse último tamanho o p95 corresponde ao máximo da amostra. Foram 336 vendas e 40.212 itens contando aquecimento, com caixa, estoque e custos conferidos.

| Itens | p50 base (ms) | Só itens | Só saldos | Combinado | Comandos base → itens | Preparação de saldos base → só saldos (ms) |
|---:|---:|---:|---:|---:|---:|---:|
| 1 | 67,00 | 68,00 | 59,35 | 67,74 | 38 → 38 | 0,42 → 0,23 |
| 10 | 87,89 | 79,28 | 83,66 | 83,24 | 65 → 56 | 1,26 → 0,64 |
| 100 | 323,44 | 377,54 | 384,47 | 358,96 | 137 → 39 | 7,19 → 2,98 |
| 500 | 1672,18 | 1689,59 | 1647,15 | 1718,35 | 537 → 45 | 43,39 → 7,11 |

Com 500 itens, o agrupamento reduziu os comandos de inserção de itens de 500 para oito. O tempo SQL médio desse trecho caiu de 840 para 750 ms, mas a mediana da venda subiu 1,0%. Para 100 itens, a mediana ficou 16,7% maior. Cada linha ainda passa pelas regras de escopo, validações e auditoria. Um item usa o mesmo código nas variantes base e itens e serve como controle de ruído.

A preparação de 500 saldos caiu de 43,4 para 7,1 ms, uma redução de 83,6%. O p50 da venda caiu 1,5% nesse tamanho e aumentou 18,9% em 100 itens. A carga já tinha todos os saldos, cenário favorável para evitar tentativas de inserção. Não atribuir toda a variação HTTP a essa etapa. Os [testes de estoque](../../../core/tests/Decisao.Core.Api.Tests/Features/StockTests.cs) cobrem primeiras entradas concorrentes e transferências entre depósitos.

## Atualização de saldos

O [ensaio SQL](balances.sql) comparou a atualização em lote atual com o uso de UUIDs de tenant e empresa resolvidos previamente no servidor, mantendo ambos os filtros. Usou as tabelas reais do banco descartável, com índices, gatilhos e auditoria. Foram duas rodadas de aquecimento e 12 medidas alternadas por tamanho e variante. As quantidades e os custos permanecem iguais e as datas são atualizadas. A transação é revertida. Medianas de execução do UPDATE com `EXPLAIN ANALYZE`, sem rede, sem disputa e sem o tempo para resolver os UUIDs na alternativa.

| Saldos | Atual (ms) | UUIDs resolvidos (ms) |
|---:|---:|---:|
| 11 | 7,14 | 7,19 |
| 100 | 48,64 | 48,54 |
| 500 | 253,54 | 248,85 |

A maior queda foi 1,8%. O teste não justifica mudar a forma de fornecer o escopo na aplicação. Manter a ordem de bloqueios, a verificação de linhas afetadas e os saldos intermediários por movimento.

## Índices

O [inventário](indexes.sql) não encontrou definições duplicadas entre os 465 índices válidos do esquema público. A comparação inclui tabela, método, chaves, collation, classes de operadores, opções, unicidade, predicados e expressões. Isso não descarta sobreposição parcial nem identifica índices sem uso em outros fluxos.

A consulta de [estornos](../../../core/src/Decisao.Core.Api/Features/Stock/StockEndpoints.cs#L413) usa igualdade em `reversal_of`. Comparei o índice atual `(company_uuid, reversal_of)` com a mesma chave e `WHERE reversal_of IS NOT NULL`. A cópia de 40.712 linhas de movimentos inclui 407 referências simuladas, apenas para medir seletividade. Mantive os demais índices. As cópias não executam gatilhos nem FKs. Uma rodada de aquecimento e seis medidas alternadas, com reconstrução da tabela a cada execução. Os tempos de leitura correspondem a 5.000 buscas por igualdade com contagem de correspondências, não à rota HTTP de estorno.

| Mediana | Completo | Parcial |
|---|---:|---:|
| Índice | 304 KiB | 40 KiB |
| Tabela com todos os índices | 18,05 MiB | 17,80 MiB |
| WAL do INSERT | 37,96 MiB | 34,83 MiB |
| Inserção (ms) | 958,31 | 866,85 |
| Leitura (ms) | 24,33 | 27,14 |

O índice isolado encolheu 86,8%, o conjunto 1,4%. A escrita da cópia ficou 9,5% mais rápida, o WAL caiu 8,3% e as buscas levaram 2,81 ms adicionais no total. Confirmar também consultas com `IS NULL` e a proporção de estornos antes de propor uma migração. A avaliação não removeu índices do Core.

## Reprodução

Este ensaio altera trechos da versão anterior à separação das vendas e à adoção de Dapper.AOT. Para preparar os fontes do experimento, use uma cópia isolada da revisão correspondente. Para medir a API atual, use o [ensaio de caixas](../../checkouts/README.md).

```bash
reference=$(mktemp -d)
git archive d5cf61b5 core bench | tar -x -C "$reference"
cd "$reference"
```

Na raiz, com os [pré-requisitos do executor](../../audit/README.md#reprodução) e portas 18428 a 18431 livres, execute as rodadas separadamente. O executor cria e encerra um PostgreSQL 18 descartável por rodada. O teste de concorrência inclui observação de locks. O teste de um caixa inclui as medições SQL de atualização de saldo e índices.

```bash
dotnet build core/Decisao.Core.slnx -c Release
work=$(mktemp -d)
python3 -B bench/sales/options/build.py "$work"
(cd "$work/core" && dotnet build src/Decisao.Core.Api -c Release)
api="$work/core/src/Decisao.Core.Api/bin/Release/net11.0"
bash bench/audit/run.sh options "$api" > "$work/single.jsonl"
SCENARIO=concurrent bash bench/audit/run.sh options "$api" > "$work/concurrent.jsonl"
```

### Comparação em Native AOT

O gerador reconstrói três versões da API anteriores à migração 0003, omitida somente nas cópias temporárias do benchmark. `before` mantém a reserva antecipada do número e a tentativa de inserir todos os saldos. `number` adia somente a numeração. `final` inclui também o filtro de saldos. Cada rodada usa um banco novo e alterna a ordem das três versões a cada bloco. A segunda inverte essa ordem. Cada caixa tem usuário e sessão próprios. Os caixas disputam a mesma sequência, os mesmos produtos e o mesmo depósito.

```bash
work=$(mktemp -d)
for mode in before number final; do
    python3 -B bench/sales/options/build.py "$work/$mode-src" "$mode"
    (cd "$work/$mode-src/core" && dotnet publish src/Decisao.Core.Api -c Release -r linux-x64 -o "$work/$mode")
done
for reverse in 0 1; do
    REVERSE_SEQUENCE=$reverse SCENARIO=concurrent bash bench/audit/run.sh sequence "$work" > "$work/native-$reverse.jsonl"
done
```

O executor verifica a sequência de números, totais, caixas, saldos e custos auditados. A [simulação de índices](distribution.sql) cria estruturas temporárias após a medição HTTP. Para verificar a proporção real de estornos, a [consulta de contagem](reversal-profile.sql) recebe a variável `company` do psql e exige uma conexão autorizada com o escopo da empresa. Ela retorna apenas contagens e percentual. A contagem pode percorrer todos os movimentos da empresa.

### Vendas pequenas e diagnóstico por sequência

Use os três executáveis Native AOT preparados acima. Cada chamada do executor inicializa um PostgreSQL exclusivo. O cenário `small` mede um item em 12 blocos por configuração após três grupos de aquecimento. A ordem das versões gira a cada bloco e se inverte a cada rodada. Cada bloco contém 12 grupos com um caixa, três grupos com dois ou dois grupos com quatro. A vazão é o total de vendas medidas dividido pela soma das durações dos blocos. Os percentis usam os tempos HTTP individuais.

```bash
for round in 0 1 2 3; do
    REVERSE_SEQUENCE=$((round%2)) SCENARIO=small bash bench/audit/run.sh sequence "$work" > "$work/small-$round.jsonl"
    if [[ $round == 1 || $round == 3 ]]; then
        SCENARIO=probe bash bench/audit/run.sh sequence "$work" > "$work/probe-$round.jsonl"
    fi
done
python3 -B bench/sales/options/summary.py "$work"
```

O cenário `probe` mede apenas a versão final. Ativa `track_commit_timestamp` e cria um [gatilho de diagnóstico](sequence-probe.sql) no banco descartável. A [consulta](sequence-times.sql) verifica se pedido e título pertencem à mesma transação. O tempo de atualização vai do início da instrução até o gatilho de linha após o UPDATE. Inclui execução e eventual espera pelo bloqueio. O tempo restante vai desse gatilho à marca de commit do PostgreSQL. Os intervalos restantes das duas sequências se sobrepõem. A marca de commit não mede o momento exato da liberação do bloqueio nem a entrega da resposta HTTP. O custo do gatilho está presente somente no diagnóstico. O [resumo](summary.py) também pode ser executado sem argumentos para ler os resultados arquivados.

### Reprodução do planejamento, dos gatilhos e das referências ativas

Com os três executáveis Native AOT em `$work`, executar em série. Cada invocação do executor cria um novo banco descartável. Os cenários de diagnóstico alteram configurações desse PostgreSQL e o experimento de referências substitui uma função nesse banco. Usar o executor, que controla o ciclo de vida do contêiner.

```bash
for seed in before number final; do
    for rev in 0 1; do
        SEED_MODE=$seed REVERSE_SEQUENCE=$rev SCENARIO=planning bash bench/audit/run.sh sequence "$work" > "$work/planning-$seed-$rev.jsonl"
    done
done
for rev in 0 1; do
    SCENARIO=triggers bash bench/audit/run.sh sequence "$work" > "$work/triggers-$rev.jsonl"
    REVERSE_SEQUENCE=$rev SCENARIO=parents bash bench/audit/run.sh sequence "$work" > "$work/parents-$rev.jsonl"
done
i=0
for mode in dynamic fixed fixed dynamic; do
    PARENT_MODE=$mode SCENARIO=steady bash bench/audit/run.sh sequence "$work" > "$work/steady-$i.jsonl"
    ((i+=1))
done
python3 -B bench/sales/options/costs.py "$work"
```

O [resumo](costs.py) sem argumentos usa os arquivos arquivados. Os tempos estão em ms e a vazão divide as vendas pela soma dos tempos de bloco. Em `planning`, os vetores SQL acrescentam ao final a quantidade de planejamentos e o tempo de planejamento por venda. Com planos preparados, uma execução pode reutilizar um plano anterior. O tempo de planejamento de comandos de primeiro nível não inclui o SQL executado dentro dos gatilhos.

Em `triggers`, o executor ativa o registro de planos após a criação dos dados sintéticos. O [extrator](triggers.py) analisa o JSON do PostgreSQL dentro do ensaio e grava somente estatísticas agregadas dos INSERTs. Cada vetor de gatilho contém chamadas e tempo médio total por venda. O plano completo permanece no contêiner efêmero. A instrumentação muda o custo da execução. Usar os tempos dos gatilhos para localizar trabalho e os ensaios sem essa instrumentação para comparar vazão.

Em `parents`, o mesmo processo final alterna as duas definições de função em seis blocos para cada combinação de tamanho e caixas. A segunda rodada inverte a ordem. A troca ocorre fora do cronômetro e pode invalidar planos. Em `steady`, o executor instala uma única definição por banco antes do aquecimento e mede 12 blocos com um item. O ensaio usa quatro rodadas na ordem original, candidata, candidata e original.

### Reprodução da migração 0003

Preparar os executáveis de `before`, `number` e `final` conforme a seção de Native AOT. Os três usam o esquema até 0002. A versão atual abaixo inclui a migração 0003. Em cada rodada, o executor cria um banco vazio, sobe os processos em sequência, prepara a loja e mede exclusivamente o executável `final`. As duas primeiras APIs são as mesmas em todas as rodadas. A terceira aplica a migração pendente nas duas rodadas centrais. O campo `scripts` registra o diário do DbUp.

```bash
current=$(mktemp -d)
ln -s "$work/before" "$current/before"
ln -s "$work/number" "$current/number"
(cd core && dotnet publish src/Decisao.Core.Api -c Release -r linux-x64 -o "$current/final")
i=0
for version in "$work" "$current" "$current" "$work"; do
    SCENARIO=release bash bench/audit/run.sh sequence "$version" > "$current/release-$i.jsonl"
    ((i+=1))
done
python3 -B bench/sales/options/costs.py "$current"
```

Cada configuração mede seis blocos após três grupos de aquecimento. Cada bloco contém dez grupos para um item e três para 100 itens. A verificação de referências inativas roda após a medição dentro de uma transação revertida. Durante a rodada, a função instalada pelo DbUp permanece inalterada.

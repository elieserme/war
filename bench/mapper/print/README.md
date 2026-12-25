# Dapper.AOT na impressão de pedidos em 24/12/2026

**Manter as quatro consultas tipadas e o reaproveitamento dos dados do contrato.** As 3.840 respostas medidas coincidiram byte a byte entre as versões. A ordem de serviço teve menor mediana de latência nos 16 pares e os dois cenários de venda em 14 de 16. O resultado inclui a eliminação de consultas repetidas e o uso dos identificadores já autenticados. O ganho não pode ser atribuído apenas ao Dapper.AOT.

## Resultados

Valores na ordem **anterior / nova**. SQL é o número de instruções por requisição. As alocações estão em bytes gerenciados por requisição, arredondados ao inteiro mais próximo.

| Impressão | SQL | p50 (ms) | p95 (ms) | Req/s | Bytes |
|---|---:|---:|---:|---:|---:|
| Venda com cliente | 12 / 9 | 4,03 / 3,35 | 6,69 / 5,96 | 232,68 / 275,54 | 65.926 / 67.038 |
| Venda sem cliente | 10 / 8 | 3,12 / 2,67 | 5,94 / 4,69 | 297,86 / 347,63 | 61.842 / 62.076 |
| Ordem de serviço | 14 / 11 | 4,75 / 3,81 | 7,86 / 6,67 | 193,76 / 234,07 | 73.287 / 74.181 |
| Pedido de compra | 6 / 6 | 2,49 / 2,37 | 4,71 / 4,33 | 352,10 / 365,19 | 31.825 / 36.136 |

A compra já consultava cada parte uma vez. A vazão desse controle variou de +8,3% na primeira rodada a +0,3% na segunda, quando o p95 subiu de 5,81 para 6,34 ms. As alocações cresceram 13,5% na compra, contra 0,4% a 1,7% nos demais casos. A projeção compartilhada evita manter leitores separados, mas esse custo desaconselha transformar a conversão em regra geral. O executável de teste cresceu 28.976 bytes.

## Auditoria das consultas

A referência é a API em `afdb8ea1`. A contagem textual de `ExecuteReaderAsync(` encontrou 377 chamadas em 85 dos 143 arquivos C# da API, excluindo `obj` e `bin`. Uma chamada pode devolver vários resultados ou executar SQL montado em tempo de execução. A contagem mede pontos de leitura no código. Não mede tráfego nem o número de consultas distintas. A classificação abaixo combina esse inventário com a revisão dos principais candidatos.

| Área | Chamadas anteriores | Decisão |
|---|---:|---|
| Contratos | 6 | Converter as projeções comuns e eliminar consultas repetidas na impressão. |
| Vendas, ordens de serviço e compras | 49 | Reutilizar as partes da impressão. Manter os lotes de escrita e validação de estoque. |
| Financeiro | 13 | Próximo candidato para revisão é a [leitura do lançamento para estorno](../../../core/src/Decisao.Core.Api/Features/Finance/ReverseTransaction.cs). Tem 16 campos e exige preservar o bloqueio na transação. |
| Relatórios e dashboard | 32 | Preservar montagem de filtros, leitura de vários resultados e formatação progressiva. A DRE já usa Dapper.AOT. |
| Plataforma e cobrança | 110 | Revisar por fluxo. Há escopos administrativos e filtros específicos que exigem testes próprios. |
| Fiscal | 62 | Manter o fluxo de emissão fora desta conversão. |
| Autenticação, segurança e usuários | 46 | Preservar leitura de permissões, sessão e revogação. |
| Estoque e sincronização | 33 | Manter lotes, cursores e processamento incremental. |
| Infraestrutura de dados, cadastros, suporte, jobs e e-mail | 26 | Manter o CRUD dinâmico e as consultas simples. |

A [implementação](../../../core/src/Decisao.Core.Api/Features/Contracts/PrintParties.cs) passou a carregar empresa, loja, parceiro e modelo com quatro projeções de uma linha. O SQL recebe o tenant e a empresa do contexto autenticado, e as chamadas usam a conexão já aberta e o cancelamento da requisição. Vendas e serviços passam os dados já carregados ao contrato. O pedido de compra usa as mesmas projeções de partes e conserva a ordem de escolha de endereço do fornecedor. O [teste dos três documentos](../../../core/tests/Decisao.Core.Api.Tests/Features/PrintPartyTests.cs) verifica as diferenças de telefone e endereço.

A mudança elimina oito leituras manuais e uma chamada escalar. As cinco unidades de código da API somadas ficaram 100 linhas menores, incluindo o arquivo novo. Os pontos de leitura manual passaram de 377 para 369. O gerador passou de três para sete interceptores e de dois para seis vínculos de cancelamento.

## Método

As duas cópias temporárias de Linux x64 usam o mesmo PostgreSQL 18 descartável, a mesma conta sintética e os mesmos documentos. O [script de compilação](build.sh) acrescenta um contador de alocações em uma rota de teste apenas nas cópias temporárias. Use esses executáveis somente em ambiente de teste isolado. A API do repositório não contém essa rota.

O [gerador de carga](measure.mjs) consulta as rotas reais de impressão, compara os corpos após descompressão byte a byte e consulta `pg_stat_statements` a cada bloco. Fizemos duas rodadas com bancos novos, invertendo a versão responsável pela preparação e a ordem inicial. Por rodada, são oito chamadas de aquecimento por versão e cenário, seguidas de oito pares de 30 chamadas HTTP sequenciais com ordem alternada. O p50 e o p95 usam as 480 amostras de cada versão por cenário. A vazão é o número de respostas dividido pela soma dos tempos HTTP. Para as alocações usamos a mediana das médias por bloco, com desconto da mediana do custo de consultar o contador do processo. Há ruído de tarefas internas e da carga do host. Os números medem a mudança conjunta de SQL e mapeamento.

## Reprodução

Na raiz, use os [pré-requisitos do teste de saturação](../../access/saturation/README.md#reprodução), .NET 11 e as dependências de Native AOT. Execute o primeiro build com a árvore de `core/` de `afdb8ea1` e o segundo com a árvore alterada, mantendo os scripts atuais em ambos. Use uma cópia temporária para a versão anterior.

```bash
work=$(mktemp -d "$PWD/core/src/Decisao.Core.Api/bin/print.XXXXXX")
mkdir "$work/base"
git archive afdb8ea1 core | tar -xf - -C "$work/base"
build=$PWD/bench/mapper/print/build.sh
(cd "$work/base" && bash "$build" "$work/before")
bash "$build" "$work/after"
BENCH_CONTROL=print bash bench/access/saturation/run.sh \
  "$work/before/out/Decisao.Core.Api" "$work/after/out/Decisao.Core.Api" shared > "$work/results.jsonl"
BENCH_CONTROL=print BENCH_REVERSE=1 bash bench/access/saturation/run.sh \
  "$work/before/out/Decisao.Core.Api" "$work/after/out/Decisao.Core.Api" shared > "$work/reverse.jsonl"
python3 bench/mapper/print/verify.py "$work" "$work/results.jsonl" "$work/reverse.jsonl"
```

O [verificador](verify.py) confere os quatro interceptores, a propagação de cancelamento, as amostras e a redução de instruções SQL. A [primeira rodada](results.jsonl) e a [rodada invertida](reverse.jsonl) contêm apenas medidas agregadas e latências.

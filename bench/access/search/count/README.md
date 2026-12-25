# Contagem na busca de produtos em 25/12/2026

**Manter o plano personalizado e a contagem sob demanda.** A comparação proposta no [perfil do catálogo](../../catalog-profile/README.md) encontrou ganhos locais ao reutilizar o plano de contagem, com perdas nos catálogos maiores. Antecipar a contagem elimina uma viagem ao banco nas páginas cheias, mas também executa a contagem quando a página já informa o total.

## Latência HTTP com um cliente

Medianas em milissegundos. Foram 2.176 requisições medidas em 192 janelas. As quatro estratégias devolveram os mesmos corpos e links normalizados, com os totais esperados.

| Produtos | Termo | Referência | Automático | Lote personalizado | Lote automático |
|---:|---|---:|---:|---:|---:|
| 100 | `pro` | 8,70 | 9,10 | 9,25 | 8,16 |
| 100 | `SKU000077` | 5,64 | 7,47 | 9,76 | 5,70 |
| 100 | `P1` | 9,45 | 8,58 | 14,52 | 18,13 |
| 1.000 | `pro` | 11,86 | 10,31 | 13,31 | 8,44 |
| 1.000 | `SKU000077` | 3,29 | 3,35 | 3,91 | 3,66 |
| 1.000 | `P1` | 21,19 | 22,60 | 40,65 | 35,36 |
| 10.000 | `pro` | 84,76 | 65,47 | 96,07 | 68,03 |
| 10.000 | `SKU000077` | 4,14 | 4,73 | 6,56 | 5,74 |
| 10.000 | `P1` | 325,00 | 340,79 | 587,60 | 538,23 |
| 100.000 | `pro` | 551,69 | 852,15 | 547,81 | 719,78 |
| 100.000 | `SKU000077` | 5,88 | 6,00 | 9,10 | 12,02 |
| 100.000 | `P1` | 3.711,03 | 3.266,14 | 5.266,45 | 5.066,69 |

A busca por `pro` com 10 mil itens caiu de 84,76 para 65,47 ms ao liberar a escolha do plano da contagem. Com 100 mil, a mesma estratégia ficou atrás nas quatro rodadas. Nessas janelas, o PostgreSQL reutilizou o plano de contagem em todas as chamadas automáticas. Mesmo sem custo de replanejamento, a mediana de planejamento e execução da contagem chegou a 845,63 ms, ante 542,60 ms na referência. No lote personalizado, a mediana HTTP ficou próxima da referência e cada variante venceu duas rodadas.

Com 100 mil itens, o lote personalizado acrescentou 3,36 ms de contagem ao SKU longo e 2.652 ms ao termo curto. A referência e a variante automática sob demanda executam o mesmo caminho quando a página é parcial. As diferenças entre elas nesses casos mostram a variabilidade das janelas. Nos cenários mais lentos foram apenas quatro observações por estratégia.

## Busca por `pro` com oito clientes e 100 produtos

As 16 janelas somaram 36.514 respostas HTTP 200. Cada alternativa superou a referência em vazão nas quatro rodadas. As diferenças percentuais usam razões pareadas e podem divergir da divisão das medianas.

| Estratégia | Req/s | Variação | p95 em ms | CPU da API em s por mil |
|---|---:|---:|---:|---:|
| Referência | 322,6 | — | 39,86 | 2,829 |
| Automático | 404,1 | +23,4% | 31,52 | 2,550 |
| Lote personalizado | 367,0 | +15,1% | 33,88 | 2,427 |
| Lote automático | 446,1 | +38,9% | 27,85 | 2,289 |

O lote automático teve a maior vazão nessa carga de páginas cheias. O ensaio concorrente não mede catálogos maiores nem termos seletivos. Na série sequencial, o PostgreSQL reutilizou o plano nas 704 contagens automáticas medidas após o aquecimento. O custo de execução variou com a distribuição dos termos. Escolher uma estratégia pelo número de produtos exigiria conhecer o tamanho do catálogo por empresa e validar um ponto de corte com cargas mistas. Esses dados ainda não sustentam esse critério.

O próximo ensaio deve investigar os termos de dois caracteres. Com 100 mil itens, a referência gastou 3,71 s em `P1` mesmo dispensando a contagem. Comparar o custo da página por tipo de filtro e ordem de leitura, preservando a busca parcial, a ordenação e o escopo autenticado.

## O que foi comparado

Cada processo executou o mesmo binário de diagnóstico .NET 11 Native AOT com uma das quatro estratégias. A [cópia temporária](variants.py) altera somente a montagem dos lotes de [FlatPageResult](../../../../core/src/Decisao.Core.Api/Infrastructure/Data/FlatPageResult.cs). Em todas as estratégias a página usa `SET LOCAL plan_cache_mode = force_custom_plan`. O ajuste vale durante a transação implícita do lote.

| Estratégia | Contagem | Plano da contagem |
|---|---|---|
| Referência (`baseline`) | Segundo lote, só quando necessário | Personalizado |
| Automático (`auto`) | Segundo lote, só quando necessário | PostgreSQL escolhe |
| Lote personalizado (`batch-custom`) | Sempre, no mesmo lote da página | Personalizado |
| Lote automático (`batch-auto`) | Sempre, no mesmo lote da página | PostgreSQL escolhe antes do `SET LOCAL` |

O [cliente](measure.mjs) cria duas empresas de tenants distintos em PostgreSQL 18 descartável. A segunda tem 21 produtos com os mesmos códigos iniciais, em outra unidade. Cada empresa também tem um produto excluído. O cliente valida unidade, número de registros, total exato e links nas páginas cheias, parciais, vazias e após o fim. Compara o corpo completo e o cabeçalho `Link` com a referência após normalizar a porta. Os dados são sintéticos, com carga em SQL apenas para montar as bases locais. As pesquisas ocorrem via HTTP com o papel de aplicação, filtros de tenant, empresa e exclusão lógica. As políticas opcionais de RLS permaneceram desativadas.

Em cada tamanho, o cliente executa `VACUUM ANALYZE`. A consulta `GET /v1/products?q=…&size=20&page=0` usa três termos. Todos os nomes começam com `Produto`, e `pro` encontra o catálogo inteiro. `SKU000077` e `P1` encontram um item cada. A busca parcial por dois caracteres tem pouca seletividade nos índices de trigramas, como observado no [ensaio anterior](../README.md).

Cada estratégia ocupa cada posição uma vez em quatro rodadas. Nas [janelas sequenciais](results.jsonl), a primeira etapa usa oito chamadas de aquecimento por termo e estratégia e as outras usam uma. Com 100 e 1.000 itens foram 24 e 12 requisições medidas por janela. Com 10 mil e 100 mil foram 3 e 1, exceto para o SKU longo, com 10 em ambos. A mediana das quatro medianas HTTP inclui a leitura da resposta. Os tempos SQL em `pg_stat_statements` são acumulados por janela, em ms. A validação confere a quantidade de páginas e contagens executadas.

No [teste concorrente](load.jsonl), um banco novo recebeu 100 produtos e o mesmo controle de isolamento. O [load2](../../../load2/main.go) usou oito clientes, quatro janelas de seis segundos por estratégia e até 160 requisições ou dois segundos de aquecimento por janela. Verificamos os códigos HTTP da carga. A variação de vazão usa a mediana das razões por rodada. O p95 é a mediana dos percentis por janela. O cenário é local, com rede de baixa latência e distribuição sintética de termos.

## Reprodução

Siga os [pré-requisitos do gerador](../../saturation/README.md#reprodução) com SDK .NET 11 para Native AOT e Go 1.27. Na raiz do repositório, execute os comandos abaixo. O seletor de estratégia existe apenas na cópia de diagnóstico.

```bash
mkdir -p core/src/Decisao.Core.Api/bin
work=$(mktemp -d "$PWD/core/src/Decisao.Core.Api/bin/bench-count.XXXXXX")
python3 -B bench/access/search/count/variants.py "$work/scratch"
(cd "$work/scratch" && TMPDIR="$work" dotnet publish src/Decisao.Core.Api -r linux-x64 -c Release -o "$work/native")
(cd bench/load2 && go build -o "$work/load2" .)
bin="$work/native/Decisao.Core.Api"
runner=bench/access/saturation/run.sh
BENCH_CONTROL=search-count bash "$runner" "$bin" "$bin" shared > "$work/results.jsonl"
BENCH_CONTROL=search-count COUNT_LOAD2="$work/load2" bash "$runner" "$bin" "$bin" shared > "$work/load.jsonl"
python3 -B bench/access/search/count/summary.py "$work/results.jsonl" "$work/load.jsonl"
```

O binário medido teve SHA-256 `054d80cb22d866b94cedce9d38a0dffeb44d90ee6bcc962e9d0ca90c9adfa463`. A publicação emitiu o aviso IL2104 de Dapper.AOT.

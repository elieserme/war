# Pesquisa de produtos por tamanho de catálogo em 24/12/2026

A [pesquisa de produtos](../../../core/src/Decisao.Core.Api/Infrastructure/Data/FlatPageResult.cs) passou a escolher o plano por termo e a contar sob demanda para `q` preenchido. Uma página parcial com resultados informa o total pelo deslocamento mais o número de registros. A primeira página vazia informa zero. Uma página cheia ou uma página vazia após a primeira ainda exige contagem exata. As demais listagens mantêm a contagem e a leitura no mesmo lote.

A mediana HTTP caiu em oito de nove cenários. Com mil produtos, o SKU completo ficou cerca de 1 ms mais lento nos quatro pares. A escolha de plano por execução acrescenta trabalho de planejamento. O ensaio mede as duas alterações juntas e não isola a causa dessa diferença.

## Resultados

São 792 requisições em 72 janelas. Valores em milissegundos na ordem **antes / depois**. A variação refere-se à latência HTTP. A última coluna conta os pares em que a nova versão foi mais rápida.

| Produtos | Termo | Contagem SQL | Página SQL | HTTP | Variação | Pares |
|---:|---|---:|---:|---:|---:|---:|
| 1.000 | SKU000777 | 0,16 / 0 | 0,15 / 0,23 | 3,56 / 4,58 | +28,4% | 0/4 |
| 1.000 | P1 | 21,92 / 0 | 20,68 / 26,61 | 45,39 / 29,81 | −34,3% | 4/4 |
| 1.000 | Produto | 6,70 / 8,56 | 7,55 / 0,12 | 17,83 / 13,73 | −23,0% | 4/4 |
| 10.000 | SKU000777 | 0,44 / 0 | 0,45 / 0,61 | 5,03 / 4,64 | −7,8% | 3/4 |
| 10.000 | P1 | 166,05 / 0 | 164,13 / 228,72 | 333,08 / 232,10 | −30,3% | 4/4 |
| 10.000 | Produto | 60,44 / 79,07 | 67,70 / 0,12 | 131,27 / 83,71 | −36,2% | 4/4 |
| 100.000 | SKU000777 | 2,59 / 0 | 2,17 / 2,27 | 9,14 / 6,52 | −28,7% | 4/4 |
| 100.000 | P1 | 992,54 / 0 | 1.603,03 / 2.341,46 | 2.592,71 / 2.345,63 | −9,5% | 4/4 |
| 100.000 | Produto | 617,72 / 484,98 | 0,14 / 0,13 | 605,71 / 493,65 | −18,5% | 4/4 |

## Planos e índices

- Com 100 mil produtos, o plano personalizado da página de SKU combinou os índices GIN existentes de nome, SKU e código de barras em 4,28 ms. O plano genérico forçado percorreu a chave primária em ordem de ID em 1.819,84 ms. Esse caso extremo não representa a mediana HTTP da versão anterior.
- Para `P1`, cada índice de trigramas devolveu 100 mil candidatos na contagem e o PostgreSQL descartou 99.999 após conferir o filtro. A página ainda percorreu o catálogo. Dispensar a contagem evitou repetir o trabalho, mas a latência continua alta. Antes de criar índices, avaliar nos clientes quando usar a rota de consulta exata por código, preservando a pesquisa parcial.
- Para `Produto`, ler os primeiros cinco produtos pela chave primária é barato. A contagem exata domina o tempo em 100 mil produtos. A viagem adicional da versão nova para contar páginas cheias merece medição em rede semelhante à de produção.
- Mantivemos os [índices existentes](../../../core/src/Decisao.Core.Api/Migrations/0001_InitialCore.sql). Os índices únicos de SKU e código de barras atendem igualdade, enquanto `q` procura um trecho em três campos normalizados.

## Como medimos

O [gerador](scale.mjs) cria uma empresa em PostgreSQL 18 descartável e popula a tabela com dados sintéticos em três etapas. O mesmo banco atende os dois executáveis Native AOT Linux x64. Cada etapa executa `VACUUM ANALYZE` e mede `GET /v1/products?q=…&size=5&page=0`, como na [busca do frontend](../../../frontend/src/layouts/app/components/search-dialog.tsx). A consulta mantém a correspondência parcial em nome, SKU e código de barras.

- `SKU000777` e `P1` correspondem a um produto cada. A pesquisa com dois caracteres reproduz o tamanho mínimo aceito pela busca global.
- `Produto` corresponde ao catálogo inteiro. É um controle para o custo de manter a contagem exata quando há uma página cheia.
- Um proprietário fez chamadas sequenciais sem concorrência. Em cada tamanho e termo, alternamos a ordem dos executáveis em quatro pares após uma chamada inicial por versão. As janelas têm 20, 10 e 3 requisições, respectivamente, para mil, 10 mil e 100 mil produtos. Cada requisição abre uma conexão HTTP local para evitar reutilizar sockets ociosos durante a preparação dos dados. O ambiente local e a distribuição sintética limitam a extrapolação para produção.
- Cada resposta precisa ter status 200, corpo idêntico ao de referência, total exato e links de paginação equivalentes após normalizar a porta. O teste confere as instruções em `pg_stat_statements`, incluindo a autorização. Quando a página já informa o total, o número de consultas de leitura cai de três para duas. A nova versão envia também um `SET LOCAL` por lote de pesquisa, sem alterar a configuração do pool. Quando a contagem é necessária, há uma viagem adicional ao banco.
- Nos [dados por janela](results.jsonl), `times` contém tempos HTTP individuais em ms, `countMs` e `pageMs` são somas dos tempos de execução SQL. Reportamos a mediana das medianas HTTP e a mediana das médias SQL de cada janela. O tempo SQL exclui planejamento e transporte.
- Os [planos de execução](results.jsonl) usam `EXPLAIN (ANALYZE, BUFFERS, TIMING OFF)` como `core_app` e a projeção da API. Cada consulta recebe os mesmos filtros de tenant, empresa e exclusão lógica. Forçar um plano genérico ou personalizado em sessão separada mostra alternativas de execução. A escolha efetiva da conexão da API pode variar com a preparação automática.

## Reprodução

Na raiz, siga os [pré-requisitos do gerador](../saturation/README.md#reprodução). Defina os caminhos absolutos dos executáveis em `before` e `after`. Cada execução cria e remove seu próprio banco.

```bash
out=$(mktemp -d)
runner=bench/access/saturation/run.sh
BENCH_CONTROL=search-scale "$runner" "$before" "$after" shared > "$out/results.jsonl"
```

Para repetir os testes anteriores de catálogo com a versão que adia a contagem como segundo executável, use `BENCH_BASELINE=aggregated` no lugar de `BENCH_BASELINE=joined` se o primeiro executável já devolver uma linha por vínculo. O [teste de paginação](../../../core/tests/Decisao.Core.Api.Tests/Features/ProductTests.cs) cobre páginas cheias, parciais, vazias e fora do intervalo.

SHA-256 dos executáveis

- Antes `16774cb167cd63ff44ac4ef37401047d45aaed0337b8ebec4fa49cf2398d0dcf`
- Depois `89ef9d8770dd34559ab3109705c78508a50bd54ed3b5480f0c37f78bebbc8bb6`

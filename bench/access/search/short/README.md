# Busca curta de produtos em 25/12/2026

Com 100 mil produtos, a mediana de `P1` caiu de **2.161 para 157 ms** na ordem por ID e de **2.154 para 160 ms** por SKU. Para `pr`, que exige contagem exata, caiu de **495 para 66 ms**. A versão nova foi mais rápida nos 48 pares de dois caracteres. A comparação usa o controle da mesma execução. A [medição anterior de 3,71 s](../count/README.md) ocorreu em outra carga.

A [listagem e a exportação de produtos](../../../../core/src/Decisao.Core.Api/Infrastructure/Data/GenericCrudEngine.cs) usam normalização direta para termos de até duas unidades UTF-16 após remover espaços nas pontas. O ganho medido é para termos de dois caracteres ASCII. Mantivemos a busca parcial nos três campos, os filtros explícitos de escopo, o plano personalizado e a contagem sob demanda. Não foi necessário alterar o esquema.

## Resultados HTTP

Foram 960 respostas HTTP 200 em 160 janelas. A tabela apresenta a mediana das quatro medianas por versão em ms. A última coluna indica quantas vezes o tempo diminuiu em quatro pares. Os controles de três ou mais caracteres mantiveram o caminho original, com pequenas oscilações nas duas direções.

| Produtos | Termo | Ordem | Antes | Depois | Pares |
|---:|---|---|---:|---:|---:|
| 100 | `P1` | ID | 6,689 | 3,885 | 4/4 |
| 100 | `P1` | SKU | 6,27 | 3,803 | 4/4 |
| 100 | `pr` | ID | 6,624 | 5,693 | 4/4 |
| 100 | `SKU000077` | ID | 6,7 | 6,855 | 1/4 |
| 100 | `pro` | ID | 5,522 | 5,476 | 3/4 |
| 1.000 | `P1` | ID | 25,967 | 4,512 | 4/4 |
| 1.000 | `P1` | SKU | 25,554 | 4,279 | 4/4 |
| 1.000 | `pr` | ID | 11,635 | 4,113 | 4/4 |
| 1.000 | `SKU000077` | ID | 3,153 | 3,085 | 3/4 |
| 1.000 | `pro` | ID | 12,645 | 12,706 | 3/4 |
| 10.000 | `P1` | ID | 208,993 | 17,765 | 4/4 |
| 10.000 | `P1` | SKU | 208,846 | 18,318 | 4/4 |
| 10.000 | `pr` | ID | 79,58 | 10,23 | 4/4 |
| 10.000 | `SKU000077` | ID | 3,53 | 3,647 | 2/4 |
| 10.000 | `pro` | ID | 75,459 | 74,571 | 3/4 |
| 100.000 | `P1` | ID | 2161,345 | 157,449 | 4/4 |
| 100.000 | `P1` | SKU | 2153,573 | 160,066 | 4/4 |
| 100.000 | `pr` | ID | 494,959 | 66,105 | 4/4 |
| 100.000 | `SKU000077` | ID | 6,632 | 6,744 | 2/4 |
| 100.000 | `pro` | ID | 456,871 | 460,774 | 1/4 |

## Consultas no PostgreSQL

O [ensaio SQL](short-plans.mjs) executou 54 planos com `EXPLAIN (ANALYZE, BUFFERS, TIMING OFF)`. Cada consulta projetou ID, nome, SKU e código de barras de até 20 produtos sem exclusão lógica, sob o papel da API, com tenant e empresa, plano personalizado e 100 mil produtos. As três expressões ocuparam cada posição uma vez. Os tempos são medianas de três execuções em ms e excluem planejamento e HTTP.

| Termo | Ordem | Função original | Normalização por campo | Campos concatenados |
|---|---|---:|---:|---:|
| P1 | ID | 2.216,922 | 158,871 | 133,917 |
| P1 | SKU | 2.219,692 | 156,098 | 132,246 |
| pr | ID | 0,195 | 0,069 | 0,078 |
| pr | SKU | 0,210 | 0,073 | 0,077 |
| 77 | ID | 20,547 | 1,569 | 1,347 |
| 77 | SKU | 20,858 | 1,587 | 1,367 |

Nos [planos registrados](plans.jsonl) da busca por `P1` em ordem de ID, cada índice de trigramas da versão original devolveu 100.001 candidatos, incluindo o registro excluído. A nova consulta percorreu a chave primária e descartou 100 mil linhas. Ainda há uma varredura para localizar um único item e comprovar que não existem outros. O tempo de busca de um termo raro continua sensível ao tamanho do catálogo.

A concatenação foi mais rápida para `P1`, mas introduziria uma regra de separação de campos e poderia alterar correspondências. A versão escolhida conserva o predicado individual de nome, SKU e código de barras. O [filtro](../../../../core/src/Decisao.Core.Api/Infrastructure/Data/SqlFilterBuilder.cs) aplica diretamente a mesma expressão de [search_text](../../../../core/src/Decisao.Core.Api/Migrations/0001_InitialCore.sql) às colunas. O padrão parametrizado continua passando por `search_text` com os mesmos escapes. Se a definição da função mudar, conferir também a expressão direta.

## Método HTTP

O [cliente](short-search.mjs) usou um banco PostgreSQL 18 descartável com dois tenants e unidades distintas. A [carga sintética](../catalog.mjs) cria 21 produtos na segunda empresa, códigos em comum e um produto excluído em cada uma. Os dois executáveis Native AOT acessaram o mesmo banco. Usamos a configuração padrão das políticas opcionais de RLS. Cada etapa executou `VACUUM ANALYZE`. A busca usa um cliente local por vez, página de 20 e ordem padrão por ID ou explícita por SKU. `P1` e `SKU000077` encontram um item cada. `pr` e `pro` encontram todos.

O cliente verifica HTTP 200, unidade, quantidade, total exato, links e igualdade do corpo com a referência. A verificação inclui páginas parciais, vazias e fora do intervalo na segunda empresa. Após uma requisição de referência por versão, a ordem das versões alterna por rodada. Cada janela tem 12, 8, 3 ou 1 requisição conforme o tamanho. As [medições](http.jsonl) incluem leitura do corpo. As janelas de 100 mil itens têm só uma observação por versão e rodada. Os resultados não estimam capacidade sob concorrência.

## Reprodução

Use os [pré-requisitos do gerador](../../saturation/README.md#reprodução) e os executáveis .NET 11 Native AOT Linux x64 de antes e depois da mudança. Na raiz do repositório, defina `before` e `after` com seus caminhos absolutos.

```bash
out=$(mktemp -d)
runner=bench/access/saturation/run.sh
BENCH_CONTROL=short-plans bash "$runner" "$before" "$before" shared > "$out/plans.jsonl"
BENCH_CONTROL=short-search bash "$runner" "$before" "$after" shared > "$out/http.jsonl"
python3 -B bench/access/search/short/summary.py "$out"
```

Para conferir as séries salvas, execute `python3 -B bench/access/search/short/summary.py bench/access/search/short`.

A publicação emitiu o aviso IL2104 de Dapper.AOT. Passaram 74 testes selecionados de produtos, autorização, cadastros, banco e infraestrutura, incluindo os [casos de busca curta](../../../../core/tests/Decisao.Core.Api.Tests/Features/ProductSearchTests.cs), além das verificações de rotas dos clientes e dos 12 interceptores. A série HTTP mede listagem. A exportação foi verificada em teste de integração.

| Executável | SHA-256 |
|---|---|
| Antes | `fd4e8bd93c2bcaebe786a6e8fa475ecda887ae7631360b1772d7f1f4a8eb86d9` |
| Depois | `d5f4505842abb35a9a5f310a8b5dd5e06c9e8fcf6a39099bf99ae65dbbf7ef8d` |

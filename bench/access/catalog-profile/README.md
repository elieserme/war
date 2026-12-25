# Busca de produtos, detalhe e categorias em 25/12/2026

A busca por `pro` perdeu **33,2% de vazão** frente ao Core de 24/12 e consumiu mais CPU da API por mil respostas nos quatro pares. O detalhe perdeu 1,9%, bem abaixo dos 28,3% do [ensaio com janelas de dois segundos](../../README-go-vs-core-2026-12-25.md). Categorias perdeu 7,5% e ficou atrás em três dos quatro pares.

## Comparação com oito clientes

Reutilizamos os dois executáveis Native AOT e o gerador do controle anterior. Foram 356.714 respostas HTTP 200 em 32 janelas de seis segundos, com 185.406 no anterior e 171.308 no atual. A ordem foi anterior, atual nos pares ímpares e atual, anterior nos pares de número par. Cada cenário teve até 160 requisições ou dois segundos de aquecimento por janela.

As colunas duplas mostram medianas na ordem anterior / atual. A variação usa a mediana das razões atual ÷ anterior por par. O p95 é a mediana dos percentis das janelas. O tamanho corresponde ao corpo descomprimido.

| Rota | Req/s | Variação | p95 em ms | CPU da API em s por mil | Bytes |
|---|---:|---:|---:|---:|---:|
| Produtos | 1.963 / 1.867 | −6,1% | 6,90 / 7,10 | 1,371 / 1,379 | 14.651 |
| Busca por `pro` | 1.001 / 669 | −33,2% | 12,76 / 18,50 | 1,657 / 2,240 | 14.651 |
| Produto por ID | 2.748 / 2.695 | −1,9% | 4,99 / 5,21 | 0,892 / 0,775 | 731 |
| Categorias | 2.082 / 1.918 | −7,5% | 6,83 / 7,14 | 1,145 / 1,270 | 3.621 |

O cenário tem uma empresa, 100 produtos e 20 categorias em PostgreSQL 18.7 descartável. Cada versão recebeu um banco com o mesmo esquema criado pelo Core atual. Mantivemos os filtros de tenant e empresa e a configuração padrão das políticas opcionais de RLS. A busca por `pro` encontra todos os produtos e entrega a mesma quantidade de registros da página sem filtro. O [ensaio com até 100 mil produtos](../search/README.md) cobre distribuições e termos diferentes.

## Perfil com um cliente

Na busca por `pro`, a contagem adicional levou **1,61 ms** dentro dos **4,40 ms** de HTTP. O mapeamento e a escrita dos campos JSON consumiram juntos cerca de **0,14 ms**. A [página](../../../core/src/Decisao.Core.Api/Infrastructure/Data/FlatPageResult.cs) força um plano personalizado e, quando cheia, abre outro lote com a mesma política para obter o total. Foram 800 planejamentos da página e 800 da contagem para 800 buscas no atual. No anterior foram 200 da página, todos na primeira rodada, e nenhum da contagem após o aquecimento.

A tabela mostra microssegundos por resposta, na ordem anterior / atual. Cada número é a mediana de quatro médias de 200 requisições. O [cliente](../../go-core/catalog_profile.py) alternou a ordem dos executáveis e realizou 40 chamadas de aquecimento por janela. Validou HTTP 200, tamanho das páginas, totais e ID do detalhe em 8.000 requisições medidas. O HTTP inclui leitura e descompressão do corpo. O PostgreSQL registrou planejamento e execução em `pg_stat_statements` para acesso, página e contagem. Zeros de planejamento indicam mediana zero após o aquecimento.

| Rota | HTTP µs | Planejamento SQL µs | Execução SQL µs |
|---|---:|---:|---:|
| Produtos | 2.008 / 1.879 | 0 / 0 | 242 / 253 |
| Busca por `pro` | 3.223 / 4.399 | 0 / 775 | 1.460 / 1.309 |
| Busca por `P0001` | 2.044 / 2.403 | 0 / 457 | 302 / 231 |
| Produto por ID | 1.231 / 1.176 | 0 / 0 | 124 / 134 |
| Categorias | 1.398 / 1.558 | 0 / 0 | 124 / 159 |

Na busca pelo SKU, o Core atual deduziu o total de um item sem contar no banco. No detalhe, uma única instrução reuniu autorização e dados. Em categorias, a execução da página ficou próxima de 29 µs em ambos os binários, enquanto a consulta de acesso passou de 79 para 114 µs. Isso explica apenas parte da diferença HTTP.

### Cronômetros no Core atual

| Rota | Acesso µs | Leitor µs | Contagem em lote separado µs | Mapeamento µs | JSON µs |
|---|---:|---:|---:|---:|---:|
| Produtos | 627 | 532 | — | 67 | 59 |
| Busca por `pro` | 661 | 2.939 | 1.606 | 73 | 64 |
| Busca por `P0001` | 639 | 1.066 | — | 15 | 15 |
| Produto por ID | integrado | 636 | — | 7 | 11 |
| Categorias | 585 | 288 | — | 18 | 18 |

Os intervalos se sobrepõem. O acesso mede a leitura do vínculo e a construção do contexto após validar o token. O leitor começa antes de executar o comando e inclui espera pelo banco, leitura, mapeamento com `ReadInto` e eventual contagem adicional. Inclui ainda a escrita com `WriteRecordJson` na lista e na busca de produtos. No detalhe e em categorias essa escrita ocorre depois da leitura. JSON exclui compressão e envio HTTP. A contagem adicional inclui sua própria ida ao banco, planejamento e execução. Somar as colunas duplicaria custos.

A cópia instrumentada foi publicada em Native AOT com o aviso de trimming IL2104 de Dapper.AOT. SHA-256 do executável de diagnóstico `d7594a8bd387bc801d34475728ac19a5439e6aa09bbe41dcd82ec1a8a05b9745`. Só o binário atual recebeu cronômetros internos. A instrumentação e o cliente único impedem extrapolar esses valores diretamente para a queda sob concorrência.

## Recomendação

Priorizar um ensaio que varie separadamente a política de planejamento da contagem e a execução da contagem no mesmo lote da página. Medir termos frequentes e SKUs seletivos em catálogos de 100 a 100 mil produtos. Preservar os totais exatos, os links de paginação, os filtros de escopo e a vantagem da página parcial. Os dados não isolam um efeito de Dapper.AOT nem justificam trocar o serializador ou retirar globalmente o plano personalizado.

## Como reproduzir

Na raiz do repositório, use as [dependências e os executáveis do controle](../../README-go-vs-core-2026-12-25.md#reprodução). Defina `OLD_CORE`, `CURRENT_CORE` e `LOAD2` com os caminhos dos executáveis. O [instrumentador](../../go-core/instrument.py) copia o código para um diretório novo e acrescenta cronômetros nessa cópia. Use o binário com cabeçalhos de medição somente no ensaio isolado.

```bash
mkdir -p core/src/Decisao.Core.Api/bin
work=$(mktemp -d "$PWD/core/src/Decisao.Core.Api/bin/bench-catalog.XXXXXX")
bash bench/go-core/run.sh previous "$OLD_CORE" "$CURRENT_CORE" "$LOAD2" "$work/results" catalog
python3 -B bench/go-core/instrument.py "$work/scratch"
(cd "$work/scratch" && TMPDIR="$work" dotnet publish src/Decisao.Core.Api -r linux-x64 -c Release -o "$work/native")
bash bench/go-core/run.sh previous "$OLD_CORE" "$work/native/Decisao.Core.Api" "$LOAD2" "$work/detail" profile
cp "$work/detail/profile.jsonl" "$work/results/"
python3 -B bench/go-core/catalog_summary.py "$work/results"
```

As séries de [vazão anterior](previous.jsonl), [vazão atual](core.jsonl) e [perfil](profile.jsonl) podem ser validadas com `python3 -B bench/go-core/catalog_summary.py bench/access/catalog-profile`. Nas séries salvas substituímos o UUID sintético do detalhe por `{id}`.

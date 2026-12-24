# Respostas pequenas do Core em 24/12/2026

## Alocações

O Core reutiliza o escritor JSON junto com o buffer até concluir a escrita assíncrona. Descarta buffers acima de 128 KiB ou com bytes pendentes. A paginação prepara os filtros escapados uma vez e monta o cabeçalho em um único `StringBuilder`.

| Operação | Antes em bytes | Depois em bytes | Redução |
|---|---:|---:|---:|
| Serializar campos com escritor já preparado | 0 | 0 | — |
| Executar o resultado de um produto | 408 | 272 | 33,3% |
| Paginação de uma página sem filtros | 1.536 | 920 | 40,1% |
| Página intermediária com filtros repetidos | 4.232 | 2.344 | 44,6% |

O [ensaio isolado](Allocations.cs) usa .NET 11 Release JIT, o mesmo produto sintético, um contexto HTTP em memória e saída em `Stream.Null`. Após 3.000 chamadas de aquecimento, mede 30.000 operações síncronas com `GC.GetAllocatedBytesForCurrentThread`. Os resultados [anteriores](alloc-old.txt) e [novos](alloc-new.txt) se repetiram nos três processos de cada versão. A medição exclui rede, banco e compressão. Para medir a versão local na raiz do repositório em Linux com o SDK do Core, execute

```bash
cd core
DOTNET_TieredCompilation=0 dotnet run --file ../bench/http/Allocations.cs -c Release
```

## Compressão

Mantivemos a negociação existente. Na [medição inicial](compression.jsonl) com o executável Native AOT anterior, o gzip reduziu os bytes do corpo em 25% a 28% no caixa e no detalhe do produto, 76% nas categorias e 87% na página de produtos. O catálogo do proprietário já tinha compressão pré-calculada e serve como controle.

| Cenário | Bytes sem compressão / gzip | CPU em s por mil chamadas sem compressão / gzip |
|---|---:|---:|
| Produto | 731 / 524 | 0,649 / 0,719 |
| Categorias | 3.621 / 866 | 0,760 / 0,837 |
| Caixas | 430 / 325 | 0,826 / 0,892 |
| Produtos | 14.651 / 1.920 | 1,024 / 1,101 |
| Catálogo | 16.983 / 2.581 | 0,615 / 0,587 |

Medianas de quatro pares com ordem alternada e 1.440 chamadas por janela, 57.600 respostas HTTP 200. O cliente Python usou oito conexões persistentes, comparou os corpos após descompressão no aquecimento e ao final de cada conexão e mediu a CPU do processo da API em Linux. O custo do cliente e a quantidade fixa de chamadas diferem do ensaio a seguir.

## Comparação HTTP em Native AOT

Usamos os mesmos dados de [vendas e catálogo](../results/core-profile-2026-12-24/README.md#método) em um PostgreSQL 18.7 descartável compartilhado pelos dois executáveis Linux x64. Antes da carga, oito consultas com e sem gzip produziram corpos idênticos depois de descomprimir. Conferimos HTTP 200, codificação, tipo de conteúdo, total de registros e links, normalizando a porta local. A comparação incluiu páginas vazias e busca com paginação.

O [load2](../load2/main.go) usou `-c 8 -time 2s -endpoints product,categories,cash,products`. A versão anterior começou as rodadas ímpares e a nova começou as pares. As 48 janelas tiveram 213.929 respostas HTTP 200. As colunas de vazão e p95 mostram as medianas de seis rodadas. A variação pareada é a mediana das seis variações percentuais calculadas dentro de cada par.

| Rota | Req/s antes | Req/s depois | Variação pareada | p95 em ms antes / depois | Pares com maior vazão |
|---|---:|---:|---:|---:|---:|
| Detalhe do produto | 2.046 | 2.356 | +5,3% | 6,86 / 5,67 | 5 de 6 |
| Lista de produtos | 1.900 | 1.968 | +4,6% | 6,96 / 6,44 | 5 de 6 |
| Categorias | 2.375 | 2.259 | +2,2% | 5,74 / 6,07 | 4 de 6 |
| Caixas | 2.505 | 2.592 | +4,0% | 5,49 / 5,26 | 4 de 6 |

Categorias teve duas quedas grandes e quatro ganhos. A mediana de vazão caiu 4,9% e o p95 piorou. A direção muda conforme a agregação. As janelas curtas e a variação na máquina limitam a conclusão sobre latência e vazão em produção. A redução das alocações foi o resultado mais estável.

SHA-256 dos executáveis e medições

- [Antes](before.jsonl) `6ab2e0772ec72d70a7004bac45b11b5bd7af7d237d2901228b78668bd5c8204b`
- [Depois](after.jsonl) `444cfdefa72ba8fe73a9a31d0c4aa67b53b2ede77c00ce38bc90714ad3ff6e1c`

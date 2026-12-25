# Core Native AOT, Go arquivado e Core anterior em 25/12/2026

O Go teve **1,78× a vazão do Core nas oito consultas principais** e venceu 29 dos 32 pares. Por rodada, as razões foram 1,56×, 1,79×, 1,97× e 1,84×. As maiores diferenças foram em categorias e detalhe de produto. Em ordens de serviço, a vazão ficou próxima e o p95 foi menor no Core.

Nas vendas concluídas, o Go processou **37,4 vendas/s** e o Core **17,4 vendas/s**. A mediana das razões foi 2,23×. O p95 chegou a 59,43 ms e 114,64 ms, respectivamente. As razões dos quatro lotes foram 2,48×, 1,87×, 1,97× e 2,88×.

Em [24/12](README-go-vs-core-2026-12-24.md), as razões eram 1,80× e 2,26×. A vazão absoluta caiu nas duas APIs, inclusive no mesmo executável Go. Para avaliar a evolução do Core, comparamos diretamente os dois binários em uma segunda série.

## Go e Core atual

As 104 janelas de consultas e login somaram 368.174 respostas HTTP 200, com 253.362 no Go e 114.812 no Core. O pico de memória residente foi de 307,0 MiB no Go e 216,6 MiB no Core. As colunas duplas seguem a ordem Go / Core.

| Cenário | Req/s Go | Req/s Core | Go ÷ Core | p50 ms | p95 ms | CPU s/1.000 | Bytes |
|---|---:|---:|---:|---:|---:|---:|---:|
| Produtos | 1.813,5 | 1.266,0 | 1,45× | 3,50 / 5,32 | 9,37 / 12,42 | 1,206 / 1,534 | 14.651 / 14.651 |
| Busca por `pro` | 837,1 | 445,0 | 1,79× | 8,72 / 16,07 | 16,85 / 31,39 | 1,244 / 2,643 | 14.651 / 14.651 |
| Detalhe do produto | 5.281,2 | 1.949,3 | 2,47× | 1,07 / 3,39 | 3,97 / 8,93 | 0,296 / 0,897 | 731 / 731 |
| Categorias | 3.547,3 | 1.415,4 | 2,51× | 1,67 / 4,62 | 5,45 / 11,98 | 0,516 / 1,244 | 3.621 / 3.621 |
| Parceiros | 1.495,4 | 1.153,1 | 1,36× | 4,06 / 5,82 | 13,18 / 13,71 | 1,083 / 1,625 | 8.951 / 8.951 |
| Caixas | 3.059,2 | 1.628,2 | 2,13× | 1,76 / 4,15 | 6,95 / 10,04 | 0,424 / 1,140 | 433 / 430 |
| Gráfico de vendas | 3.156,3 | 1.517,6 | 2,09× | 1,95 / 4,38 | 5,93 / 10,93 | 0,503 / 1,135 | 1.416 / 1.416 |
| Ordens de serviço | 748,4 | 705,3 | 1,03× | 9,01 / 10,18 | 22,85 / 19,61 | 2,814 / 2,885 | 34.202 / 34.022 |

### Cenários fora do agregado

Os corpos das respostas podem diferir mesmo com o mesmo número de registros. O painel do Go cobre o dia e o do Core cobre 30 dias. A rota de relatórios lista o catálogo sem gerar PDFs. O login inclui a verificação da senha. A última linha mede vendas concluídas por segundo com um cliente.

| Cenário | Req/s Go | Req/s Core | Go ÷ Core | p50 ms | p95 ms | CPU s/1.000 | Bytes |
|---|---:|---:|---:|---:|---:|---:|---:|
| Vendas | 876,4 | 759,0 | 1,13× | 7,63 / 9,18 | 18,91 / 21,69 | 2,700 / 2,550 | 31.682 / 32.662 |
| Títulos | 1.266,5 | 878,4 | 1,44× | 5,27 / 7,56 | 12,64 / 18,90 | 1,739 / 2,090 | 19.632 / 20.732 |
| Resumo do painel | 1.076,5 | 727,1 | 1,50× | 6,70 / 10,09 | 13,24 / 19,04 | 0,771 / 1,704 | 1.560 / 2.167 |
| Catálogo de relatórios | 9.443,4 | 2.065,1 | 4,67× | 0,54 / 3,14 | 2,31 / 8,44 | 0,113 / 0,748 | 16.523 / 16.983 |
| Login | 26,9 | 22,9 | 1,19× | 261,17 / 343,24 | 526,66 / 520,15 | 100,776 / 94,379 | 1.529 / 1.573 |
| Venda concluída | 37,4 | 17,4 | 2,23× | 23,68 / 51,28 | 59,43 / 114,64 | — | — |

## Core atual contra o Core de 24/12

O Core atual teve **9,7% menos vazão** nas oito consultas principais e venceu 13 dos 32 pares. As razões por rodada foram 0,96×, 0,98×, 0,88× e 0,83×. As colunas duplas seguem a ordem anterior / atual. Na coluna de razão, valores acima de 1 favorecem o atual.

A busca por `pro` perdeu 29,2% de vazão na mediana das razões e consumiu mais CPU por mil respostas nos quatro pares. Categorias perdeu 15,7% e também ficou atrás nos quatro pares. Detalhe de produto perdeu 28,3% e ficou atrás em três. Já o catálogo de relatórios ganhou cerca de 35% e o p95 caiu de 7,86 para 5,17 ms.

Na conclusão de vendas, cada versão venceu dois lotes. As razões foram 0,89×, 1,15×, 0,91× e 1,01×. O próprio Core atual variou de 17,4 vendas/s na comparação com Go para 35,4 vendas/s no controle. A variação entre séries recomenda cautela com diferenças pequenas.

O controle somou 270.845 respostas HTTP 200, com 136.424 no anterior e 134.421 no atual. Os picos de memória residente foram 218,7 e 228,4 MiB, respectivamente.

**Próximo passo recomendado.** Antes de ampliar RLS, repetir a busca de produtos, o detalhe e as categorias em janelas mais longas. Comparar a listagem com e sem `q=pro`, separando o tempo de acesso e execução SQL, a leitura das linhas e a serialização. Manter os filtros de tenant e empresa. A medição atual não determina a causa da perda.

| Cenário | Req/s anterior | Req/s atual | Atual ÷ anterior | p50 ms | p95 ms | CPU s/1.000 | Bytes |
|---|---:|---:|---:|---:|---:|---:|---:|
| Produtos | 1.308,7 | 1.108,5 | 0,83× | 5,61 / 6,54 | 11,62 / 13,21 | 1,459 / 1,777 | 14.651 / 14.651 |
| Busca por `pro` | 801,7 | 613,5 | 0,71× | 8,82 / 12,49 | 16,72 / 17,91 | 1,872 / 2,331 | 14.651 / 14.651 |
| Detalhe do produto | 2.127,5 | 1.705,5 | 0,72× | 3,35 / 3,95 | 6,87 / 9,14 | 1,004 / 1,109 | 731 / 731 |
| Categorias | 2.156,6 | 1.784,8 | 0,84× | 3,15 / 4,05 | 7,62 / 7,92 | 1,144 / 1,245 | 3.621 / 3.621 |
| Parceiros | 1.349,1 | 1.318,4 | 1,01× | 5,53 / 5,62 | 10,04 / 10,56 | 1,610 / 1,669 | 8.951 / 8.951 |
| Caixas | 1.655,0 | 1.882,1 | 1,13× | 3,78 / 3,76 | 10,32 / 7,93 | 1,253 / 1,081 | 430 / 430 |
| Gráfico de vendas | 1.804,8 | 1.826,2 | 1,04× | 3,99 / 3,92 | 8,14 / 7,91 | 1,090 / 1,141 | 1.416 / 1.416 |
| Ordens de serviço | 745,8 | 846,6 | 1,05× | 10,03 / 9,01 | 16,89 / 14,78 | 2,698 / 2,806 | 34.022 / 34.022 |
| Vendas | 786,0 | 890,2 | 1,04× | 9,14 / 8,17 | 18,44 / 16,25 | 2,333 / 2,365 | 32.662 / 32.662 |
| Títulos | 1.078,6 | 1.192,5 | 1,07× | 6,75 / 6,27 | 12,41 / 10,76 | 1,989 / 1,911 | 20.732 / 20.732 |
| Resumo do painel | 864,6 | 787,4 | 1,06× | 8,73 / 9,33 | 15,39 / 17,34 | 1,564 / 1,787 | 2.167 / 2.167 |
| Catálogo de relatórios | 2.126,7 | 2.850,7 | 1,35× | 3,42 / 2,55 | 7,86 / 5,17 | 0,987 / 0,667 | 16.983 / 16.983 |
| Login | 25,5 | 34,4 | 1,40× | 271,26 / 239,36 | 463,39 / 345,98 | 88,121 / 90,363 | 1.573 / 1.573 |
| Venda concluída | 35,9 | 35,4 | 0,96× | 27,43 / 27,10 | 38,61 / 39,66 | — | — |

## Evidências e limites

Nas duas comparações, as 800 vendas medidas retornaram HTTP 201. Cada base de escrita terminou com 310 vendas e R$ 6.200,00 em caixa, incluindo preparação e aquecimento. Este ensaio local com janelas curtas, catálogo pequeno e um caixa não estima a capacidade de produção com várias lojas nem o custo de ativar RLS. Não houve emissão fiscal.

- Comparação principal com [Go](results/go-vs-core-2026-12-25/go.jsonl), [Core](results/go-vs-core-2026-12-25/core.jsonl) e [vendas](results/go-vs-core-2026-12-25/writes.jsonl).
- Controle com [Core anterior](results/go-vs-core-2026-12-25/control/previous.jsonl), [Core atual](results/go-vs-core-2026-12-25/control/core.jsonl) e [vendas](results/go-vs-core-2026-12-25/control/writes.jsonl).

## Ambiente e método

- Linux x64, Intel Core i5-1035G7 com oito processadores lógicos. Cliente, APIs e PostgreSQL 18.7 na mesma máquina. HTTP local persistente sem TLS. Uma API sob carga por vez. Jobs desligados, armazenamento em memória e e-mail simulado.
- Na comparação principal, cada API usou um banco novo com seu esquema no mesmo contêiner descartável. No Go, usamos o esquema declarativo arquivado, 173 permissões e um plano padrão, com `MIGRATE_AT_START=false`. No Core, usamos o DbUp na inicialização, sem ativar as políticas opcionais de RLS. O papel de aplicação não tinha privilégios de superusuário.
- No controle, o Core atual preparou os dois bancos com o mesmo esquema. Confirmamos que o binário anterior aplicou zero scripts. Essa comparação mede a diferença entre executáveis sobre o esquema atual. Ela não isola cada otimização nem o efeito das mudanças de esquema.
- Cada banco recebeu uma empresa sintética, 20 categorias, 40 parceiros, 40 ordens de serviço, um caixa aberto e 100 produtos de R$ 10,00 com 100 unidades cada. Verificamos 100 vendas, 100 títulos e R$ 2.000,00 no caixa antes de executar `VACUUM ANALYZE`.
- Em cada comparação, o [gerador de carga](load2/main.go) executou quatro pares de 13 cenários com oito clientes simultâneos e janelas de dois segundos. A referência iniciou os pares ímpares e o Core atual iniciou as rodadas 2 e 4. Aquecimento de até 160 chamadas ou dois segundos por cenário. O login de preparação ficou fora da medição.
- Para as escritas, recriamos os bancos e aquecemos cada API com dez vendas adicionais. Um cliente enviou quatro lotes de 50 vendas por API, em ordem alternada, via `POST /v1/sales-orders` com `complete=true`, duas unidades de um produto e R$ 20,00 em dinheiro. O tempo inclui montagem, leitura e validação da resposta. Conferimos HTTP 201, IDs distintos por base, estado concluído, total, pagamento e vínculo com o caixa. Verificamos o acumulado após cada lote.
- As tabelas mostram medianas de quatro janelas ou lotes. A razão é a mediana das quatro divisões dentro dos pares. O agregado usa a média geométrica das razões das oito primeiras rotas com pesos iguais. A CPU inclui só o processo da API. O tamanho corresponde ao corpo recebido. O pico de memória residente foi amostrado a cada 100 ms.

## Reprodução

Usamos .NET 11 Native AOT sobre a revisão `a88d26e5` com as alterações locais do Core e o mesmo binário Go do [ensaio de 24/12](README-go-vs-core-2026-12-24.md). Os hashes SHA-256 identificam os executáveis medidos. A revisão sozinha não reproduz as árvores locais.

| Executável | SHA-256 |
|---|---|
| Go | `03b0268ae91c49bc9cde41f2f3ae36c7b60c1f4bc81821efa94cf48a89264eed` |
| Core anterior | `dbf76763b96053aa742138687f4e41ae5e3c95efc28764e1e105f8028604cd5f` |
| Core atual | `fd4e8bd93c2bcaebe786a6e8fa475ecda887ae7631360b1772d7f1f4a8eb86d9` |
| load2 | `e61fff25b97f562a0e09b1e4f0dcb9bc1031299b66c8a38864698ce86456e523` |

O [script](go-core/run.sh) e o [cliente](go-core/measure.py) consolidam o protocolo da comparação com Go e foram usados no controle. Execute na raiz com Podman, ferramentas cliente do PostgreSQL, OpenSSL, curl, Python 3, Go 1.27 e SDK .NET 11 com suporte a Native AOT. Para incluir o controle, defina `OLD_CORE` com o caminho do binário anterior compatível com o esquema atual.

```bash
work=$(mktemp -d)
(cd archive/api && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -mod=readonly -o "$work/go-api" ./cmd/decisao)
(cd bench/load2 && go build -o "$work/load2" .)
dotnet publish core/src/Decisao.Core.Api -r linux-x64 -c Release -o "$work/current"
bash bench/go-core/run.sh go "$work/go-api" "$work/current/Decisao.Core.Api" "$work/load2" "$work/run"
if [[ -n ${OLD_CORE:-} ]]; then
    bash bench/go-core/run.sh previous "$OLD_CORE" "$work/current/Decisao.Core.Api" "$work/load2" "$work/run/control"
fi
python3 -B bench/go-core/summary.py "$work/run"
```

Para validar as séries salvas e recalcular as tabelas, execute `python3 -B bench/go-core/summary.py bench/results/go-vs-core-2026-12-25`.

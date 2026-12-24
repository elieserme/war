# bench

O [ensaio com até quatro caixas](sales/options/README.md) compara agrupamento de itens, preparação e atualização de saldos, índices e esperas na numeração dos pedidos.

O [benchmark de auditoria](audit/README.md) mede o custo dos gatilhos em vendas e compara duas consultas da lixeira.

O [benchmark do Core e do backend-ef arquivado](ef/README.md) compara consultas autenticadas e vendas concluídas com PostgreSQL 18.

O [benchmark de vendas](sales/README.md) compara pedidos de 1 a 500 itens antes e depois das consultas e gravações em lote.

O [teste integrado do QuestPDF](README-questpdf-2026-12-23.md) compara o Core Native AOT com os dois geradores de PDF.

O [benchmark dos relatórios](README-reports-2026-12-23.md) mede a geração de JSON, CSV e PDF no Core com um e quatro clientes.

A [repetição após quatro rodadas de otimização](README-go-vs-core-2026-12-23-optimized.md) compara a vazão e a latência das duas APIs com a referência inicial.

O [benchmark de 23/12/2026](README-go-vs-core-2026-12-23.md) compara o Core em .NET 11
Native AOT com a API Go preservada em `archive/api/`. Os relatórios anteriores usam os
caminhos e as versões da época de cada medição.

O `load2` mede requisições por segundo, latência até a leitura completa da resposta,
CPU e memória do processo da API. O campo `statuses` registra erros de transporte como
`err` e falhas na leitura do corpo como `read_err`. Confira os códigos HTTP antes de
comparar vazão e latência.

## The tool

`load2/` is a Go program (no dependencies outside the standard library):

```
cd bench/load2 && mise exec -- go build -o load2 .
```

It signs in once (`-email`, `-password`), then hits every endpoint of `-endpoints` for
`-time` with `-c` clients, and writes one JSON line per endpoint with the requests per
second, the percentiles, the CPU seconds per 1000 requests and the RSS of the process
(`-pid`).

## Running a comparison

`run-final.sh` runs the four APIs of the comparison (the Go with fiber v3 and no row level
security, the Rust without it, and the two older builds) in alternating rounds, so the
machine drifts the same for everyone:

```
./run-final.sh
```

The endpoints are the ones of the everyday use: `health`, `signin`, `openapi`, `products`,
`search`, `product`, `categories`, `partners`, `sales`, `titles`, `cash`, `dashboard`,
`chart`, `reports`, `service-orders`.

The `results/` directory has the rounds of the comparison of the PRs #20 (Go) and #21
(Rust): the medians of the rounds are the numbers in their descriptions.

## Paired slices, for a machine that drifts

On a laptop the clock of the CPU moves faster than a round lasts, and rounds of minutes per
API cannot resolve ±20%. `paired.sh` compares two builds in pairs of short slices (one of
each, the order flipped every pair) and `pairs/` takes the median of the ratios of the pairs,
where the drift cancels. `README-fiber-vs-huma.md` is the comparison it was made for.

## A warning about the signin

The Rust API answers 415 when the body of a request has no `Content-Type` (the Go one does
not ask for it). A harness that forgets the header measures a fast error instead of the
argon2 of the password: the tool sends it for every request with a body.

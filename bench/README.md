# bench

O [ensaio de vendas com um e quatro caixas](checkouts/README.md) compara o Core Native AOT antes e depois das otimizações e confere os efeitos de cada operação.

A [decisão entre Go e Core](decision/RESULTS.md) compara custos da autorização, leituras e vendas com os contratos dos clientes e o bloqueio de contas.

O [protótipo JIT com EF Core e Dapper](jit/README.md) avalia a migração em banco vazio, o desempenho e a cobertura de RLS e auditoria.

O [piloto de RLS](rls/PILOT.md) verifica o isolamento de tenant e empresa e mede o custo do contexto de leitura em um banco descartável.

O [ensaio de RLS em marcas e modelos](rls/brands/README.md) verifica o isolamento dos filhos em páginas, detalhes e sincronização.

A [D63 em modelos de contrato](rls/contracts/README.md) compara cadastro e impressão com RLS, incluindo ativação e reversão em banco descartável.

O [teste do pool](rls/pool/README.md) compara quatro limites de conexão, a consulta do vínculo e os planos SQL da autorização.

O [ensaio financeiro](mapper/finance/README.md) compara latência, alocações e repetição de operações em parcelas, baixas e estornos.

A [auditoria de leituras e impressão](mapper/print/README.md) mede o efeito de reutilizar dados em vendas, ordens de serviço e compras.

A [busca curta de produtos](access/search/short/README.md) compara planos SQL e latência HTTP para termos de dois caracteres em até 100 mil itens.

A [comparação das estratégias de contagem](access/search/count/README.md) mede a busca de produtos com até 100 mil itens e a vazão com oito clientes em um catálogo pequeno.

O [perfil de produtos e categorias](access/catalog-profile/README.md) compara as versões do Core com oito clientes e mede planejamento SQL, contagem, mapeamento e escrita do JSON com um cliente.

A [pesquisa de produtos](access/search/README.md) compara contagem, página e planos SQL com mil, 10 mil e 100 mil produtos.

O [ensaio por operação](access/operations/README.md) mede lista, busca e detalhe de produtos com pesos fixos de perfis e oito clientes.

O [teste do catálogo de produtos](access/catalog/README.md) alterna lista, busca e detalhe com janelas de oito segundos e repete o controle com oito clientes.

O [ensaio por perfil de acesso](access/roles/README.md) compara o custo de devolver uma linha por perfil ou uma por vínculo, incluindo uma listagem de controle.

O [ensaio de saturação do PostgreSQL](access/saturation/README.md) mede o custo da consulta combinada com quatro empresas, 12 usuários e até 48 chamadas simultâneas.

O [ensaio de autorização e detalhe por ID](access/README.md) compara viagens ao banco, latência, CPU da API e tempo SQL para produtos, categorias, unidades e cores.

O [ensaio de respostas pequenas](http/README.md) compara alocações de JSON e paginação, compressão e desempenho HTTP em Native AOT.

O [perfil do Core em 24/12/2026](results/core-profile-2026-12-24/README.md) mede o SQL de acesso, a pré-compressão do catálogo e o bloqueio de saldo em vendas.

A [repetição de 25/12/2026](README-go-vs-core-2026-12-25.md) compara o Core com o Go arquivado e com o executável anterior do Core sobre o mesmo esquema. Inclui os scripts para repetir as medições.

O [benchmark de 24/12/2026](README-go-vs-core-2026-12-24.md) compara o Core Native AOT com a API Go arquivada em 13 cenários e na conclusão de vendas em dinheiro.

A [comparação de Npgsql e Dapper.AOT](mapper/README.md) mede cinco cenários em Native AOT, incluindo alocações, tamanho do executável e mapeamento manual.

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

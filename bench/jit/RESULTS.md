# Avaliação do protótipo em 25/12/2026

**Recomendo manter a arquitetura atual do Core e continuar com o EF apenas no piloto.** Na rodada final, quatro leituras de catálogo perderam mais de 10% de vazão e as quatro operações de marca ultrapassaram 15% de aumento no p50. As cinco vendas ficaram dentro do limite de p50, com piora no p95 em três tamanhos. O relatório JSON ganhou 37,3% de vazão usando Dapper em ambos os lados. Não é possível atribuir o ganho ao EF.

O benefício observado para desenvolvimento é concentrar o escopo, a exclusão lógica e as projeções tipadas. O protótipo ainda exige conciliar o mapeamento EF com o mecanismo genérico do Core, e o esforço de manutenção não foi medido. Manter RLS como segunda camada nas tabelas cobertas e preservar os gatilhos de auditoria onde há escrita direta.

Consulte o [escopo, método e plano](README.md). As variações comparam o JIT ao Native AOT da mesma rodada. Nas vendas, o número depois de `post-` indica a quantidade de itens. O relatório é a lista de preços em JSON. Os limites de triagem são +15% para o p50 de gravação e −10% para requisições por segundo em leituras.

## Isolamento e auditoria

O [teste de controle](CatalogProbeTests.cs) usa duas marcas sintéticas de contas diferentes e a conexão da aplicação. A listagem EF mostrou apenas a marca autorizada. A consulta SQL sem predicado de escopo produziu os seguintes resultados.

| Configuração | Sem contexto | Com contexto da primeira empresa |
|---|---:|---:|
| RLS desabilitado | 2 | 2 |
| RLS forçado | 0 | 1 |

Os filtros funcionaram nos caminhos EF exercitados. Uma consulta Dapper esquecendo o predicado teria o mesmo alcance do SQL direto. A verificação do vínculo e a atribuição correta das duas chaves continuam necessárias mesmo com RLS.

Para marcas, o interceptor registrou criação, alteração, exclusão lógica e restauração na ordem esperada, com ator e valores anterior e novo na alteração. Em ambas as configurações um UPDATE direto autorizado afetou uma linha e gerou **zero** eventos de alteração em `audit_logs` sem o gatilho. A transação de controle foi revertida. RLS limita as linhas acessíveis e não supre essa lacuna de auditoria.

## Binários medidos

SHA-256 dos artefatos locais, para identificar as rodadas.

- Executável Native AOT de referência `ac216339b55ef6c559cfb775900bdb04506360380ff65211509704eee6c42d2f`
- DLL JIT intermediária sem pool `4c47ff395d3cebf9ad813759a3f16d551330d5a76ae74f1836b557372b7f5e1e`
- DLL JIT final com pool `1a418cfc2d1b4f297d2a87d0654b39e19206e9035dd2712874aaacba92457133`

## Verificação da versão com pool

- Build Release sem erros ou avisos e publicação JIT concluída. OpenAPI idêntico ao da referência e teste Python de rotas dos clientes aprovado.
- Dez testes focados aprovados. São parte da suíte maior.
- Com RLS forçado em nove tabelas, 389 de 389 testes aprovados, incluindo os três novos controles. Sem RLS, 382 de 382 casos aplicáveis aprovados. Os sete casos que exigem bloqueio por RLS foram excluídos nessa configuração.
- A suíte inclui banco vazio, uma única migration registrada, segunda execução sem pendências e recusa de banco ocupado. O teste de reutilização alternou chamadas concorrentes de duas contas e conferiu listas, detalhe próprio e 404 para o registro alheio.

## Leitura dos resultados

Os binários, o acesso a dados e a origem do evento de auditoria de marca mudaram juntos. A implementação experimental ainda prepara comandos do mecanismo genérico e pode recarregar a entidade rastreada depois da validação. São candidatos a investigação antes de atribuir o custo ao EF. O p50 de criação de marca na própria referência variou de 6,75 a 14,46 ms entre as rodadas. Use as comparações pareadas de cada rodada. A variação externa impede estimar o ganho isolado do pool.

A primeira rodada usou uma versão intermediária com opções construídas por contexto. A versão final compartilha as opções e reutiliza contextos. A variável `JIT_NO_POOL=1` da versão final desativa apenas a reutilização.

Os [totais SQL](totals.txt) coincidiram nos quatro bancos. As quatro primeiras linhas representam vendas, itens com custo, saldos e caixa. Cada banco fechou 126 vendas, 16.526 itens, receita de R$ 165.260,00, custo de R$ 66.104,00 e saldo de 483.474 unidades em 500 produtos. As linhas seguintes comparam eventos e revisões por tipo.

## Rodada final com pool

[Dados brutos](results.jsonl). RSS ao final de 195.584 KiB no AOT e 351.460 KiB no JIT (+79,7%). É uma amostra pontual da memória residente.

| Operação | Medida | Native AOT | JIT | Variação | p95 AOT (ms) | p95 JIT (ms) |
|---|---|---:|---:|---:|---:|---:|
| brand-create | p50 ms | 14,46 | 21,80 | +50,7% | 32,38 | 42,87 |
| brand-update | p50 ms | 12,13 | 21,20 | +74,8% | 27,44 | 37,47 |
| brand-delete | p50 ms | 12,07 | 22,94 | +90,0% | 22,40 | 40,92 |
| brand-restore | p50 ms | 14,80 | 28,22 | +90,6% | 32,10 | 55,91 |
| post-1 | p50 ms | 64,21 | 55,92 | -12,9% | 97,04 | 126,73 |
| post-10 | p50 ms | 119,37 | 127,09 | +6,5% | 153,56 | 148,49 |
| post-50 | p50 ms | 191,97 | 184,55 | -3,9% | 220,49 | 299,20 |
| post-100 | p50 ms | 299,13 | 303,14 | +1,3% | 332,81 | 346,12 |
| auth/me | req/s | 703,45 | 727,13 | +3,4% | 11,38 | 11,16 |
| products | req/s | 700,17 | 595,86 | -14,9% | 11,15 | 12,78 |
| product | req/s | 855,95 | 723,59 | -15,5% | 10,82 | 10,85 |
| stock | req/s | 398,75 | 473,18 | +18,7% | 24,26 | 17,16 |
| sales | req/s | 69,26 | 82,72 | +19,4% | 96,98 | 77,84 |
| sale | req/s | 642,43 | 651,61 | +1,4% | 10,28 | 10,80 |
| titles | req/s | 523,92 | 592,02 | +13,0% | 12,45 | 11,10 |
| cash | req/s | 691,52 | 699,01 | +1,1% | 9,26 | 9,35 |
| report | req/s | 392,11 | 538,48 | +37,3% | 21,26 | 15,55 |
| brands | req/s | 705,23 | 585,72 | -16,9% | 13,51 | 15,96 |
| units | req/s | 965,66 | 578,85 | -40,1% | 9,23 | 13,02 |
| post-500 | p50 ms | 1181,10 | 1113,71 | -5,7% | 1378,74 | 1238,62 |

## Rodada intermediária sem pool

[Dados brutos](unpooled.jsonl). RSS ao final de 191.592 KiB no AOT e 347.756 KiB no JIT.

| Operação | Medida | Native AOT | JIT | Variação | p95 AOT (ms) | p95 JIT (ms) |
|---|---|---:|---:|---:|---:|---:|
| brand-create | p50 ms | 6,75 | 13,58 | +101,3% | 13,18 | 26,54 |
| brand-update | p50 ms | 5,83 | 11,85 | +103,1% | 15,64 | 26,53 |
| brand-delete | p50 ms | 6,11 | 11,60 | +89,8% | 13,97 | 27,07 |
| brand-restore | p50 ms | 6,64 | 15,97 | +140,4% | 13,99 | 32,04 |
| post-1 | p50 ms | 29,60 | 41,59 | +40,5% | 36,85 | 45,45 |
| post-10 | p50 ms | 66,80 | 79,76 | +19,4% | 115,03 | 107,57 |
| post-50 | p50 ms | 119,13 | 118,36 | -0,6% | 134,51 | 138,46 |
| post-100 | p50 ms | 142,28 | 156,08 | +9,7% | 206,99 | 207,66 |
| auth/me | req/s | 733,65 | 1183,90 | +61,4% | 7,81 | 5,62 |
| products | req/s | 424,50 | 382,14 | -10,0% | 19,23 | 22,08 |
| product | req/s | 667,25 | 615,16 | -7,8% | 12,36 | 13,36 |
| stock | req/s | 472,87 | 527,66 | +11,6% | 16,74 | 14,56 |
| sales | req/s | 56,16 | 65,61 | +16,8% | 117,18 | 96,46 |
| sale | req/s | 539,81 | 550,47 | +2,0% | 14,10 | 12,98 |
| titles | req/s | 302,70 | 365,10 | +20,6% | 20,86 | 17,31 |
| cash | req/s | 435,61 | 425,03 | -2,4% | 16,41 | 17,42 |
| report | req/s | 400,35 | 462,42 | +15,5% | 16,99 | 15,48 |
| brands | req/s | 721,53 | 490,38 | -32,0% | 10,47 | 15,89 |
| units | req/s | 884,18 | 562,90 | -36,3% | 11,08 | 15,47 |
| post-500 | p50 ms | 1461,39 | 1531,55 | +4,8% | 1777,33 | 1792,99 |

# Acesso e leitura por ID em uma consulta no Core

Este ensaio avaliou a primeira versão da consulta combinada. O [ensaio por perfil](roles/README.md) avalia a versão que devolve uma linha por vínculo.

## Escopo

A [consulta de detalhe](../../core/src/Decisao.Core.Api/Infrastructure/Data/AuthorizedDetail.cs) usa o SQL do [leitor de vínculos](../../core/src/Decisao.Core.Api/Infrastructure/Security/MembershipReader.cs) para obter o tenant e a empresa na mesma instrução que busca o registro. O vínculo é reavaliado a cada chamada. O banco só associa o registro se o usuário corresponder ao token, a sessão e o vínculo estiverem ativos e o perfil puder ler o recurso. O Core reúne as permissões de todos os perfis antes de verificar o acesso e serializar os campos permitidos.

Um vínculo sem permissão continua distinguível de um registro ausente. Os [testes](../../core/tests/Decisao.Core.Api.Tests/Features/AuthorizedDetailTests.cs) cobrem troca de perfis com o mesmo token, suspensão, encerramento de sessão, acesso entre empresas e exclusão lógica. IDs inválidos seguem o fluxo original para preservar a precedência de 401 e 403 sobre 400.

## Detalhe e lista de produtos

Com o [load2](../load2/main.go), executamos seis pares de duas janelas por versão com `-c 8 -time 2s -endpoints product,products`. A ordem foi alternada, começando pela versão anterior. Foram 109.537 respostas HTTP 200. A lista permaneceu no caminho anterior como controle.

| Operação | Req/s antes / depois | p95 em ms antes / depois | CPU da API em s/1.000 antes / depois |
|---|---:|---:|---:|
| Detalhe | 2.520 / 2.907 | 5,52 / 4,83 | 0,962 / 0,767 |
| Lista | 1.900 / 1.958 | 6,77 / 6,78 | 1,371 / 1,339 |

O detalhe ganhou vazão em cinco dos seis pares e consumiu menos CPU da API nos seis. As medianas de vazão variaram +15,3% no detalhe e +3,1% na lista. A variação do controle mostra que a máquina também influenciou as medições.

## Leituras sequenciais

Um cliente Python com conexão persistente fez quatro pares por rota, com 20 chamadas de aquecimento e 300 medidas por versão em cada par. Conferimos o JSON em todas as 9.600 respostas. O tempo HTTP inclui a leitura e a conversão do JSON. A execução SQL soma os tempos no PostgreSQL por janela de 300 chamadas, sem a rede. As colunas mostram as medianas das quatro rodadas.

| Detalhe | p50 HTTP em ms | p95 HTTP em ms | Execução SQL em ms por 300 chamadas |
|---|---:|---:|---:|
| Produto | 1,006 → 0,927 | 2,263 → 2,095 | 40,00 → 36,74 |
| Categoria | 0,923 → 0,928 | 2,123 → 2,036 | 30,13 → 40,77 |
| Unidade | 0,911 → 0,870 | 2,112 → 1,895 | 29,60 → 38,50 |
| Cor | 0,926 → 0,897 | 2,078 → 2,006 | 29,19 → 39,72 |

As quatro rotas passaram de 600 para 300 instruções em cada janela. O custo SQL aumentou em três delas. O PostgreSQL executa uma junção adicional para eliminar uma ida ao banco.

## Oito clientes e volume fixo

Em outra base descartável com a mesma preparação, o cliente Python enviou seis pares de 2.400 chamadas por versão e por detalhe, totalizando 115.200 respostas HTTP 200. O cliente usou gzip, oito conexões persistentes e 25 chamadas de aquecimento antes de cada janela. Verificamos o corpo no aquecimento e ao fim de cada conexão. As colunas mostram medianas por versão. O tempo SQL é a soma da execução no banco em cada janela, excluindo o planejamento.

| Detalhe | Req/s antes / depois | p95 em ms | CPU da API em s/1.000 | Execução SQL em ms por 2.400 chamadas | Pares com maior vazão |
|---|---:|---:|---:|---:|---:|
| Produto | 1.938 / 2.095 | 7,15 / 6,44 | 1,152 / 0,969 | 592 / 621 | 3 de 6 |
| Categoria | 2.312 / 2.553 | 5,74 / 4,91 | 1,004 / 0,812 | 333 / 479 | 6 de 6 |
| Unidade | 2.473 / 2.411 | 5,07 / 5,36 | 0,950 / 0,858 | 314 / 536 | 3 de 6 |
| Cor | 2.476 / 2.596 | 5,13 / 4,86 | 0,954 / 0,800 | 308 / 462 | 6 de 6 |

A queda de 2,5% na mediana de unidades motivou uma repetição em banco novo com dez pares de 4.800 chamadas por versão. Nessas 96.000 chamadas, a mediana subiu de 2.373 para 2.556 req/s e o p95 caiu de 5,33 para 4,99 ms. A versão nova ganhou vazão em oito pares e gastou menos CPU da API nos dez. A execução SQL subiu de 657 para 914 ms por janela e custou mais nos dez pares.

Mantivemos a consulta combinada nos quatro detalhes, com benefício de CPU na API e redução de viagens ao banco. O [ensaio posterior com quatro empresas](saturation/README.md) encontrou perda de vazão quando o banco esgotou a cota de CPU. Adiar a expansão para outras rotas.

## Método e limites

Usamos .NET 11 Native AOT Linux x64 e PostgreSQL 18.7 local com `pg_stat_statements` e registro de planejamento. Os dois executáveis compartilharam um banco por ensaio, com o mesmo proprietário e os mesmos dados do [perfil anterior](../results/core-profile-2026-12-24/README.md#método). Cada par começou pela versão anterior nas rodadas ímpares e pela nova nas pares. Comparamos os corpos, o tipo de conteúdo, os cabeçalhos de paginação e a negociação de gzip e identidade nas quatro rotas e na lista de produtos. Desconsideramos a diferença de porta nos links.

Um usuário com vários perfis pode receber mais de uma linha do PostgreSQL para um mesmo registro. O Core lê o registro uma vez e reúne as permissões antes de responder. As medições usaram um único perfil por usuário. Os testes funcionais incluem múltiplos perfis. A carga local não estima a capacidade de um banco saturado nem o efeito da distância entre o servidor HTTP e o banco.

[Load2 anterior](before.jsonl) · [Load2 novo](after.jsonl) · [Sequencial](single.jsonl) · [Oito clientes](parallel.jsonl) · [Repetição de unidades](units.jsonl)

SHA-256 dos executáveis medidos

- Antes `444cfdefa72ba8fe73a9a31d0c4aa67b53b2ede77c00ce38bc90714ad3ff6e1c`
- Depois `9b42fda8e5e526f3d4281bbdf138434543c573fce00880788e4f41e685767804`

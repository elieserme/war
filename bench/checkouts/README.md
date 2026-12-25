# Core Native AOT com um e quatro caixas

Comparação local de 25/12/2026 entre `5aebab86` e o Core otimizado. Os dois binários usam .NET 11.0.101 em Linux x64, o mesmo servidor PostgreSQL 18 com bancos independentes e RLS forçado nas nove tabelas do piloto. O teste segue a [comparação com Go](../decision/RESULTS.md). A carga e a concorrência mudaram, por isso a referência aqui é o próprio Core recompilado.

## Resultado

Em seis execuções completas, cada versão concluiu 2.334 vendas, incluindo 2.160 cronometradas. Todos os caixas e totais conferiram. A queda de CPU por venda foi de aproximadamente 5% nos dois cenários. Com um caixa, o p95 caiu 9,6%. O p50 de 32,51 ms ficou acima da meta exploratória de 16 ms. A variação em /v1/auth/me ficou longe dos 30% desejados. Os dados não demonstram ganho relevante na autorização ou no HTTP isolado.

| Operação | Clientes | Req/s antes | Req/s depois | Variação | Pares com ganho | p50 ms antes / depois | p95 ms antes / depois | CPU ms/req antes / depois |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| /health/live | 4 | 3286,51 | 3484,88 | +1,2% | 14/24 | 0,88 / 0,83 | 2,63 / 2,60 | 0,47 / 0,46 |
| /v1/auth/me | 4 | 1097,09 | 1089,62 | +0,4% | 13/24 | 3,34 / 3,35 | 5,27 / 5,39 | 1,93 / 1,94 |
| /v1/products?size=20 | 4 | 1428,25 | 1439,72 | +0,6% | 15/24 | 2,46 / 2,45 | 4,25 / 4,21 | 1,31 / 1,30 |
| sale | 1 | 30,25 | 31,13 | +4,8% | 17/24 | 32,84 / 32,51 | 43,23 / 39,06 | 12,00 / 11,33 |
| sale | 4 | 33,44 | 34,45 | +4,7% | 13/24 | 114,48 / 114,30 | 141,35 / 138,48 | 12,33 / 11,67 |

**Quatro caixas.** O resultado agregado esconde uma diferença importante. Quando a referência subiu primeiro ([1](run1/results.jsonl), [2](run2/results.jsonl), [3](run3/results.jsonl)), a variação pareada de vazão foi de −7,1%. Com a versão nova iniciada primeiro ([4](run4/results.jsonl), [5](run5/results.jsonl), [6](run6/results.jsonl)), foi de +8,9%. As séries ocorreram em blocos, portanto o horário e a ordem de criação dos bancos também podem influenciar. Não há evidência estável de aumento de capacidade com quatro caixas. Uma tentativa interrompida antes da conferência SQL foi repetida e excluída do agregado.

Para conferir os números, execute `python3 -B bench/checkouts/summary.py` na raiz. Acrescente `bench/checkouts/run{1..3}` ou `bench/checkouts/run{4..6}` para separar os grupos. O próximo ensaio deve isolar as instâncias e medir o tempo de espera pelo bloqueio da sequência de venda, mantido até o commit. O teste atual não identifica a causa da espera.

## Método

O [cliente](measure.py) cria uma empresa com um proprietário e três vendedores, cada um com sessão de caixa própria. Os quatro compartilham loja, depósito, produto e conta. Cada venda concluída movimenta uma unidade de custo R$ 4 e recebe R$ 10 em dinheiro. Cada operador repete uma operação com o mesmo UUID após descartar a resposta. O cliente exige HTTP 201 e depois 200, verifica o caixa, os valores e a ocultação do custo para vendedores.

Por banco são quatro operações repetidas, 25 vendas de aquecimento e 360 vendas cronometradas. O cliente verifica o resumo de cada caixa. As [consultas de conferência](check.sql) complementam os [totais de venda, estoque e financeiro](../ef/verify-core.sql). O resumo exige 389 vendas e 389 revisões de criação, R$ 3.890 de créditos, R$ 1.556 de custo e 611 unidades restantes. Os totais de auditoria são comparados entre versões.

Cada execução alterna a ordem dos binários em quatro pares após aquecimento. As colunas mostram medianas das rodadas. A variação é a mediana das razões de vazão depois/antes em cada par, que pode diferir da razão entre medianas. A latência inclui o cliente Python, HTTP local, leitura e validação da resposta. CPU usa os contadores de usuário e sistema do processo da API em /proc, com resolução limitada em rodadas curtas. Exclui PostgreSQL e cliente. O ensaio não mede alocações nem simula a distribuição de carga de produção.

## Reprodução

Na raiz, com SDK .NET 11 e ferramentas de Native AOT, Python 3.14, Podman, OpenSSL, curl e cliente PostgreSQL. Usar máquina isolada de redes externas, pois a API escuta em todas as interfaces. O [executor](run.sh) usa portas temporárias, bancos descartáveis inicializados pelo DbUp, dados sintéticos, armazenamento em memória e e-mail simulado.

```bash
set -euo pipefail
work=$(mktemp -d)
git archive 5aebab86 core | tar -x -C "$work"
(cd "$work/core" && dotnet publish src/Decisao.Core.Api -c Release -r linux-x64 -o "$work/before")
(cd core && dotnet publish src/Decisao.Core.Api -c Release -r linux-x64 -o "$work/after")
for i in 1 2 3 4 5 6; do
    export START_CANDIDATE_FIRST=$((i > 3))
    bash bench/checkouts/run.sh "$work/before/Decisao.Core.Api" "$work/after/Decisao.Core.Api" "$work/run$i"
done
python3 -B bench/checkouts/summary.py "$work"/run{1..6}
```

## Escopo da validação

- O Core preserva Native AOT, Dapper.AOT, DbUp e o piloto de RLS. A leitura de preço já carrega os dados para validar estoque e lotes. Os meios de pagamento e categorias financeiras compartilham uma ida ao banco. O CRUD agrupa pai e filhos em até 128 comandos na mesma transação, na ordem original. O snapshot de auditoria continua posterior à gravação.
- A API evita materializar outra string para um JWT já verificado e reutiliza a função que escreve os cabeçalhos HTTP. Cada requisição autenticada continua consultando a situação da sessão e do acesso no banco. A rota /v1/auth/me inclui outras consultas, portanto seu resultado mede o fluxo inteiro.
- Em Release passaram 388 testes do Core, a conferência das rotas auditadas, 11 interceptores Dapper.AOT, 9 testes de conciliação e o teste nativo x64. A publicação AOT apresentou o aviso IL2104 do Dapper.AOT nas duas versões. O worker fiscal foi publicado localmente.
- Nas suítes selecionadas passaram 48 testes desktop, 109 mobile e 81 frontend. A espera pelo histórico de devoluções falhou durante as primeiras execuções sob carga. Passou isoladamente e na repetição completa com um worker. As suítes dos clientes usam simulações. Este resultado não cobre homologação fiscal externa, carga real de loja, ARM64 ou implantação.

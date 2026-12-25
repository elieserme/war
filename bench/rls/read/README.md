# Reutilização de SQL nos lotes de leitura

O [PgReadBatch](../../../core/src/Decisao.Core.Api/Infrastructure/Data/PgReadBatch.cs) transforma os parâmetros posicionais de cada instrução em nomes distintos para o lote. O comando mantém o contexto local de RLS e as consultas na mesma transação implícita.

O cache por processo tem 128 posições. O hash escolhe a posição e a comparação completa verifica o texto, a ordem e a quantidade de parâmetros de cada instrução. Uma colisão substitui o modelo. Cada chamada cria os próprios parâmetros. Conexões, valores e resultados ficam fora do cache. Lotes acima de 8.192 caracteres ou 128 parâmetros continuam funcionando sem retenção. Os limites contêm o consumo de memória e podem ser revistos com dados de produção.

## Montagem isolada

Em 25/12/2026, um programa temporário .NET 11 Release x64 comparou a montagem de um lote com contexto, contagem e página de cores. As duas versões receberam as mesmas três strings e os mesmos pares de UUIDs. Para comparar o custo de montagem, o programa materializou uma lista de parâmetros Npgsql em ambas. A API otimizada adiciona os parâmetros diretamente ao comando. O ensaio excluiu a execução no PostgreSQL, a autorização e o HTTP.

O [registro](assembly.txt) mostra rodada, uso do cache, nanossegundos por montagem e bytes alocados por montagem na thread. Cada bloco fez 50.000 montagens, com ordem alternada e compilação em camadas desligada. Excluindo o aquecimento da rodada zero, a mediana passou de 2.849,8 para 1.300,9 ns. As alocações passaram de 3.984 para 1.656 bytes por montagem, queda de 58,4%. Outras 5.000 comparações concorrentes com 257 variantes, referências repetidas, nulos, literais e SQL longo preservaram texto, nomes e valores.

## Medição HTTP

Seis bancos PostgreSQL 18 descartáveis, dois binários Native AOT linux-x64 e dois pools de 20 conexões. O [cliente](../pilot.mjs) compara os corpos e verifica acessos cruzados com duas empresas e duas cores por empresa. As 9.720 amostras incluem o controle com a política desligada. A tabela considera apenas as 6.480 com RLS ativo, 1.080 por rota e versão.

| Cores | p50 anterior (ms) | p50 atual (ms) | p95 anterior (ms) | p95 atual (ms) |
|---|---:|---:|---:|---:|
| Detalhe | 1,817 | 1,778 | 3,495 | 3,446 |
| Lista | 1,976 | 1,923 | 3,689 | 3,674 |
| Contagem | 1,777 | 1,733 | 3,588 | 3,413 |

Cada rota teve mediana menor em quatro das seis execuções. A lista passou de 2,072 para 1,902 ms nas três primeiras. Ao inverter a ordem dos binários, passou de 1,899 para 1,938 ms. O ganho HTTP agregado é pequeno e sensível à ordem. Manter a otimização pela redução de alocações. Não há evidência suficiente para afirmar que a regressão da [comparação anterior](../dapper/README.md) foi eliminada.

## Reprodução

O [patch](before.patch) restaura a implementação anterior à otimização em uma cópia temporária do Core. Ambos os binários usam Dapper.AOT. Na raiz do repositório, com SDK .NET 11, Podman e ferramentas do PostgreSQL, execute

```sh
set -e
out=$(mktemp -d)
mkdir -p "$out/base" "$out/reverse"
cp core/{Directory.Build.props,global.json} "$out/base/"
tar -C core --exclude=bin --exclude=obj --exclude='.env*' --exclude='*.pem' --exclude='*.pfx' -cf - src | tar -xf - -C "$out/base"
patch -p0 -d "$out/base" < bench/rls/read/before.patch
dotnet publish "$out/base/src/Decisao.Core.Api" -c Release -r linux-x64 -o "$out/old"
dotnet publish core/src/Decisao.Core.Api -c Release -r linux-x64 -o "$out/new"
export COMPARE_SCOPED=1 BENCH_CONTROL=color-pilot COMPARE_USERS=0 BATCH_DETAIL=0
old="$out/old/Decisao.Core.Api"
new="$out/new/Decisao.Core.Api"
for i in 1 2 3; do
    bash bench/access/saturation/run.sh "$old" "$new" shared > "$out/http-$i.jsonl"
done
for i in 1 2 3; do
    bash bench/access/saturation/run.sh "$new" "$old" shared > "$out/reverse/http-$i.jsonl"
done
cp bench/rls/read/summary.py "$out/"
python3 "$out/summary.py"
```

Para recalcular os dados registrados, execute `python3 bench/rls/read/summary.py`.

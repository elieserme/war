# CPU da API e custo da sincronização

## Resultados de 25/12/2026

As 72 janelas somaram 82.259 leituras, 10.963 atualizações e 10.920 exclusões lógicas. Passaram as verificações de conteúdo, isolamento, auditoria e retomada nos três bancos. Os valores abaixo são agregados por configuração. A vazão inclui todas as rotas e o p95 corresponde apenas à leitura da primeira página.

| Índice adicional | Clientes | Escritas | Req/s com 1 CPU | 2 CPUs | 4 CPUs | p95 com 1 CPU (ms) | 2 CPUs | 4 CPUs |
|:---|---:|---:|---:|---:|---:|---:|---:|---:|
| Sem | 8 | 5% | 239 | 207 | 232 | 50,3 | 62,9 | 59,8 |
| Sem | 8 | 20% | 195 | 187 | 192 | 64,8 | 87,4 | 87,9 |
| Sem | 8 | 40% | 223 | 212 | 201 | 63,9 | 77,0 | 82,5 |
| Sem | 32 | 5% | 254 | 237 | 241 | 161,8 | 207,3 | 206,8 |
| Sem | 32 | 20% | 212 | 227 | 227 | 221,1 | 250,7 | 262,2 |
| Sem | 32 | 40% | 227 | 250 | 244 | 161,3 | 153,5 | 205,8 |
| Com | 8 | 20% | 263 | 274 | 275 | 48,0 | 54,8 | 60,9 |
| Com | 32 | 20% | 269 | 353 | 283 | 182,5 | 197,1 | 192,2 |

Com os índices atuais, uma CPU deu o menor p95 de leitura em cinco dos seis perfis. Com 32 clientes e 40% de escritas, duas CPUs elevaram a vazão em 10% e reduziram o p95 de leitura em 5%. Nesse perfil, o p95 de PUT subiu de 279,5 para 287,9 ms e o de DELETE de 285,7 para 293,7 ms. Com quatro CPUs disponíveis, o consumo médio da API ficou entre 1,38 e 1,46 CPU e o PostgreSQL chegou a 2,92 das três CPUs.

Com 20% de escritas, o índice experimental elevou a vazão e reduziu o p95 de leitura nas seis combinações de concorrência e afinidade. A maior vazão ocorreu com duas CPUs e 32 clientes. A [série anterior](../mix/README.md) mostrou variação entre execuções. Este controle cobre um único percentual e a ordem dos índices não está perfeitamente equilibrada.

### Tempo médio por página com os índices atuais

| CPUs | Autorização (ms) | Posições (ms) | Apresentação (ms) | Projeção incluída na apresentação (ms) | Montagem (ms) | JSON (ms) | Endpoint (ms) |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 13,87 | 17,92 | 25,50 | 0,62 | 0,36 | 0,56 | 74,86 |
| 2 | 13,22 | 21,84 | 24,46 | 0,67 | 0,34 | 0,73 | 74,89 |
| 4 | 12,06 | 21,27 | 22,78 | 0,67 | 0,34 | 0,73 | 70,19 |

A projeção alocou cerca de 106 KiB por página, a montagem 79 KiB e a conversão final para JSON 55 KiB. Juntas, as três etapas consumiram de 1,54 a 1,74 ms por página. Posições e apresentação somaram de 43,4 a 46,3 ms, incluindo espera pelo banco. Outras etapas do endpoint, como aquisição de conexão e confirmação da transação, também contribuem para o total.

Manter o serializador e evitar dimensionar a API para quatro CPUs com base neste ensaio. Priorizar a investigação das consultas e da espera pelo banco em homologação. Comparar uma e duas CPUs com recursos isolados e a carga real antes de definir o limite de produção. O índice continua experimental.

A [comparação seguinte](../scope/README.md) mede o efeito dos UUIDs autenticados nas consultas de sincronização com uma e duas CPUs.

## Método

O [ensaio de carga proporcional](../mix/README.md) foi adaptado para comparar a mesma API Native AOT com afinidade de uma, duas ou quatro CPUs lógicas. O [executor](../../../../access/saturation/run.sh) inicia três instâncias do mesmo binário e confere a afinidade em `/proc`. As máscaras são `2`, `2-3` e `0,2-3,5`. Nesta máquina as quatro CPUs da última máscara pertencem a quatro núcleos físicos distintos. A CPU 5 compartilha núcleo físico com a CPU 1 do cliente Node. O PostgreSQL 18 tem cota de três CPUs, sem afinidade exclusiva. API, banco e cliente compartilham o host. As medições representam esta máquina local.

As instâncias usam pool de 20 conexões cada. Só uma recebe carga por vez. A API com uma CPU prepara os dados sintéticos e confere os cursores finais. O cliente compara as páginas de aquecimento de cada instância byte a byte com a referência de uma CPU, inclusive o cursor. O mesmo usuário da empresa envia GETs de 100 itens, PUTs e DELETEs em perguntas distintas. A validação cobre auditoria, isolamento entre tenants, exclusão lógica e repetição das alterações pelo cursor.

São três bancos descartáveis. Para cada combinação, as instâncias trabalham em janelas consecutivas de seis segundos, com pelo menos 128 leituras de aquecimento por janela. A ordem é 1/2/4, 2/4/1 e 4/1/2. Há 8 ou 32 clientes. Com os índices atuais, 5%, 20% ou 40% das requisições são escritas. O controle com índice parcial de perguntas usa 20% de escritas. A segunda execução inverte a ordem dos índices e dos perfis. Cada janela começa em uma empresa intacta com 2.000 perguntas. A D62 permanece ativa no ensaio.

O [patch de instrumentação](trace.patch) é aplicado em uma cópia temporária. A resposta traz um cabeçalho de diagnóstico apenas nesse binário. O [cliente](../measure.mjs) acumula por janela os tempos e bytes de todas as primeiras páginas medidas. A instrumentação tem custo próprio. As comparações de afinidade usam o mesmo binário instrumentado.

- A autorização inclui a interpretação inicial da consulta e do cursor. Posições mede as consultas em lote. Apresentação inclui o acesso aos registros, seus filhos e a projeção. O tempo de projeção já está dentro de apresentação.
- Projeção mede a criação dos objetos de resposta dos recursos, montagem mede a composição das alterações e JSON mede `ToJsonString()`. Os três trechos são síncronos. As alocações usam a diferença de `GC.GetAllocatedBytesForCurrentThread()` por trecho. Não representam o total da requisição.
- Os tempos internos são de relógio e incluem eventuais pausas de agendamento. O tempo do endpoint termina após gerar a string JSON, antes da escrita HTTP e da compressão. O tempo no cliente inclui a transferência e a descompressão. A CPU do processo vem de `/proc` e a do banco do cgroup.
- O [resumo](summary.py) calcula a vazão de todas as operações incluindo a conclusão das últimas requisições, reúne as amostras para o p95 de cada rota e mostra os p95 de leitura dos três bancos em separado. A CPU média é expressa em unidades de uma CPU lógica. Os tempos internos médios em ms e as alocações médias em bytes são ponderados pelo número de páginas.

## Reprodução

Para conferir as amostras arquivadas, execute `python3 bench/rls/sync/company/cpu/summary.py`. Para repetir em Linux isolado, confira a topologia com `lscpu -p=CPU,CORE`. Use .NET 11, Podman com cgroup v2 e cota de CPU, taskset, patch, Node, Python 3 e cliente PostgreSQL. Execute na raiz do repositório.

```sh
set -e
work=$(mktemp -d)
bash bench/rls/timing/build.sh "$work/cpu" cpu
api="$work/cpu/out/Decisao.Core.Api"
for i in 0 1 2; do
    SYNC_CPU_RUN="$i" SYNC_MIX=1 SYNC_FIXED=1 CATALOG_REVERSE="$((i % 2))" \
        BENCH_CONTROL=sync-company bash bench/access/saturation/run.sh "$api" "$api" limited > "$work/run-$i.jsonl"
done
python3 bench/rls/sync/company/cpu/summary.py "$work"
```

Use apenas execuções encerradas com sucesso. As verificações de cursor e auditoria são feitas após a última medição de cada banco.

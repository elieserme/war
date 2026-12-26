# Identificadores de escopo na sincronização

## Resultados de 25/12/2026

A série mediu 62.753 operações, incluindo 49.668 leituras, 6.553 atualizações e 6.532 exclusões lógicas. Passaram a comparação dos corpos HTTP no aquecimento, a repetição do cursor entre versões, a auditoria e as verificações de isolamento. As setas indicam a referência e a versão com UUIDs autenticados, nessa ordem.

| CPUs da API | Clientes | Escritas | Req/s | p95 GET (ms) | Execução SQL das perguntas (ms/página) |
|---:|---:|---:|---:|---:|---:|
| 1 | 8 | 5% | 250 → 236 | 50,5 → 47,5 | 1,914 → 0,365 |
| 1 | 8 | 20% | 163 → 201 | 91,7 → 65,8 | 2,702 → 0,417 |
| 1 | 8 | 40% | 199 → 210 | 69,4 → 63,7 | 2,049 → 0,375 |
| 1 | 32 | 5% | 233 → 249 | 170,6 → 162,0 | 3,396 → 0,477 |
| 1 | 32 | 20% | 202 → 211 | 209,3 → 203,9 | 3,464 → 0,522 |
| 1 | 32 | 40% | 190 → 198 | 179,7 → 187,2 | 3,290 → 0,648 |
| 2 | 8 | 5% | 215 → 231 | 60,4 → 52,9 | 2,868 → 0,489 |
| 2 | 8 | 20% | 181 → 219 | 88,0 → 71,4 | 2,802 → 0,504 |
| 2 | 8 | 40% | 195 → 205 | 83,4 → 78,0 | 2,672 → 0,523 |
| 2 | 32 | 5% | 222 → 255 | 208,5 → 178,9 | 7,171 → 1,055 |
| 2 | 32 | 20% | 219 → 234 | 239,4 → 244,2 | 6,987 → 1,287 |
| 2 | 32 | 40% | 193 → 254 | 192,7 → 155,2 | 6,630 → 1,004 |

A consulta de apresentação de perguntas passou de 3,874 para 0,649 ms e de 130,2 para 51,2 blocos por página. O consumo médio de CPU do banco caiu de 12,257 para 10,515 ms por operação. A vazão agregada passou de 205 para 225 req/s. O p95 de leitura agregado passou de 190,0 para 175,3 ms. Os agregados reúnem perfis com diferentes volumes de respostas e não representam uma distribuição de produção.

Nas 9.260 observações de processos ativos da nova versão, 6.963 estavam sem evento de espera registrado, 1.815 com evento de cliente, 376 de entrada ou saída, 104 de bloqueios incluindo LWLock e duas de temporização. As esperas de bloqueio representaram cerca de 1,1% das observações em ambas as versões. A amostra não indica predominância de bloqueios.

Manter a alteração no Core. Uma CPU teve menor p95 de leitura em cinco dos seis perfis da nova versão e duas CPUs tiveram maior vazão em quatro. A escolha do limite de produção continua dependente de homologação com a distribuição real de tráfego. O teste local não usou o índice experimental nem alterou o serializador.

## Mudança

A [consulta inicial](../../../../../core/src/Decisao.Core.Api/Features/Sync/SyncCursor.cs) confere em uma única linha os UUIDs autenticados, o identificador da empresa e a ausência de exclusão lógica. A consulta também valida o histórico e define tenant e empresa locais à transação. Se o vínculo com a empresa ativa não existir no snapshot, a página retorna o erro já existente `410 sync_reset`. A transação usa `RepeatableRead`.

As [consultas da página](../../../../../core/src/Decisao.Core.Api/Features/Sync/Feed/GetChanges.cs) usam os UUIDs autenticados diretamente na apresentação, na leitura das exclusões e na conferência de registros restaurados. A versão anterior resolvia os identificadores a partir do código da empresa com duas funções SQL em cada uma dessas consultas. Os filtros adicionais de estabelecimento, usuário e permissões continuam na seleção de posições.

O texto da consulta de apresentação de cada recurso fica na definição da entidade. Os IDs das posições e das exclusões são materializados diretamente em um array, eliminando a lista intermediária e a cópia para o parâmetro PostgreSQL. A projeção de registros e a escrita do JSON permanecem iguais. A [medição anterior](../cpu/README.md) detalha as alocações desses trechos. A série atual não mede bytes alocados.

## Método

Dois bancos PostgreSQL 18 descartáveis com RLS da D62 ativo e os índices originais. O [executor](../../../../access/saturation/run.sh) inicia o binário anterior e o candidato Native AOT com afinidade de uma ou duas CPUs e pool de 20 conexões por processo. Só uma instância recebe carga por vez. O primeiro banco mede referência e candidato com uma CPU e depois com duas. O segundo inverte a ordem das quatro instâncias e dos perfis. O PostgreSQL tem cota de três CPUs. A API usa as CPUs lógicas 2 ou 2 e 3, o cliente usa a CPU 1. O host é compartilhado, sem isolamento exclusivo dos núcleos.

O [cliente](../measure.mjs) mantém a [carga proporcional](../mix/README.md) de 5%, 20% ou 40% de escritas com 8 ou 32 clientes. São 48 janelas de seis segundos com uma empresa intacta por janela. O controle de conteúdo compara cada resposta de aquecimento com a referência, inclusive o cursor. As escritas são alternadas entre atualizações e exclusões de perguntas. Após a janela de estabilização, o cliente retoma o cursor na instância medida e na referência. Confere os IDs e conteúdos esperados, as exclusões lógicas e a auditoria.

A [coleta SQL](database.mjs) isola a consulta de apresentação das perguntas por texto e confere uma execução por página. Os tempos de planejamento e execução vêm de `pg_stat_statements`. Uma conexão separada observa os processos ativos da conta operacional em cerca de 110 amostras por janela, a intervalos de 50 ms. Um processo pode aparecer em várias amostras. A ausência de evento de espera pode incluir execução ou espera de agendamento. A amostragem não mede espera pelo pool da API e pode perder eventos breves.

## Reprodução

Execute `python3 bench/rls/sync/company/scope/summary.py` para conferir as amostras arquivadas. As colunas finais mostram o p95 de leitura por banco em ms. Para repetir em Linux isolado com .NET 11, Podman, cgroup v2, cliente PostgreSQL 18, Node, Python 3, taskset e patch, execute na raiz do repositório.

```sh
set -e
work=$(mktemp -d)
bash bench/rls/timing/build.sh "$work/base" scope-before
dotnet publish core/src/Decisao.Core.Api -r linux-x64 -c Release -o "$work/api"
for i in 0 1; do
    SYNC_COMPARE=1 SYNC_MIX=1 SYNC_FIXED=1 CATALOG_REVERSE="$i" BENCH_CONTROL=sync-company \
        bash bench/access/saturation/run.sh "$work/base/out/Decisao.Core.Api" "$work/api/Decisao.Core.Api" limited > "$work/run-$i.jsonl"
done
python3 bench/rls/sync/company/scope/summary.py "$work"
```

O [patch de referência](before.patch) é aplicado somente na cópia de compilação. Considere apenas execuções concluídas com sucesso, pois as últimas verificações ocorrem após a coleta das latências.

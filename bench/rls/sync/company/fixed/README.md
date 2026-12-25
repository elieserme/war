# Sincronização com CPU limitada e janelas fixas

## Resultados de 25/12/2026

As 16 janelas somaram 13.462 páginas medidas, 1.568 atualizações e 1.434 exclusões lógicas. Os quatro bancos passaram nas verificações de isolamento, retomada, repetição do cursor e auditoria.

| Clientes | Índice adicional | GET/s | GET p95 (ms) | PUT p95 (ms) | DELETE p95 (ms) | CPU banco | CPU API |
|---:|:---|---:|---:|---:|---:|---:|---:|
| 8 | Sem | 118 | 98,1 | 69,4 | 79,3 | 98,3% | 35,9% |
| 8 | Com | 118 | 97,3 | 76,4 | 86,6 | 97,7% | 44,6% |
| 32 | Sem | 127 | 376,6 | 335,6 | 341,3 | 97,7% | 38,6% |
| 32 | Com | 188 | 277,9 | 255,1 | 259,4 | 97,4% | 52,4% |

| Clientes | Índice adicional | GETs | PUTs | DELETEs | SQL de posições médio (ms) | Blocos por consulta | WAL por escrita (bytes) |
|---:|:---|---:|---:|---:|---:|---:|---:|
| 8 | Sem | 2.851 | 705 | 622 | 14,409 | 1.175,1 | 2.059 |
| 8 | Com | 2.853 | 583 | 549 | 4,474 | 360,9 | 2.204 |
| 32 | Sem | 3.136 | 121 | 118 | 29,355 | 1.169,8 | 1.928 |
| 32 | Com | 4.622 | 159 | 145 | 4,911 | 230,0 | 2.286 |

Com 32 clientes, o índice aumentou a vazão de leitura em 48% e reduziu o p95 de leitura em 26%. O p95 caiu nos quatro bancos. Com oito clientes, melhorou apenas nos dois bancos em que o índice foi testado primeiro. A vazão de leitura ficou estável e as escritas concluídas caíram de 1.327 para 1.132. O WAL médio por escrita aumentou 7% com oito clientes e 19% com 32.

O banco operou perto da cota nas duas concorrências. A proporção de escritas também muda quando o número de leitores passa de seis para trinta. Manter o índice experimental até medir em homologação uma carga com a proporção de escritas e a folga de CPU esperadas em produção. Esta série local não determina o ponto de equilíbrio entre os perfis.

A [série com três CPUs para o banco](../mix/README.md) controla a proporção de escritas em cada concorrência.

## Método

A [carga na mesma empresa](../README.md) foi repetida com o mesmo binário Native AOT em lotes, pool de 20 conexões e RLS da D62 ativo. Cada um dos quatro bancos PostgreSQL 18 descartáveis recebeu 64.000 perguntas e 64.000 centros de custo distribuídos entre 32 empresas. Os bancos de número 2 e 4 invertem a ordem de índices e de concorrência. O índice parcial de perguntas só existe no ensaio.

O [executor](../../../../access/saturation/run.sh) fixa o cliente Node na CPU lógica 1 e a API na CPU lógica 2, em núcleos físicos distintos nesta máquina. A cota do contêiner PostgreSQL é de 10 ms por período de 10 ms, equivalente a uma CPU. O controlador de afinidade do contêiner não estava disponível. O sistema operacional agenda o banco nos processadores disponíveis. Não houve reserva exclusiva de núcleos, memória ou armazenamento. A CPU do banco vem do tempo de uso do cgroup e a da API dos tempos de usuário e sistema do processo. Cada percentual usa uma CPU como referência.

O [cliente](../measure.mjs) aquece com pelo menos 128 leituras por bloco, zera as estatísticas SQL e admite novas operações por seis segundos. Cada cliente espera a resposta antes de iniciar outra operação. Um cliente atualiza perguntas, outro faz exclusões lógicas e os demais sincronizam páginas iniciais de 100 itens da mesma empresa. O total de operações varia com a latência. Os últimos pedidos terminam após o fechamento da janela. A vazão e o uso de CPU incluem esse tempo. Os percentis agrupam as amostras HTTP individuais. As quatro últimas colunas do [resumo](../summary.py) mostram o p95 de leitura em cada banco.

A validação mantém as verificações do ensaio anterior, incluindo acesso de outro tenant, repetição do cursor após a janela de estabilização e conferência das auditorias por empresa, tenant, ID, ação, usuário presente e valor. As escritas atuam em registros distintos. O volume de WAL por alteração usa os comandos UPDATE da tabela e pode variar com checkpoints. A comparação relevante é entre índices dentro desta série. A série anterior usou CPU compartilhada sem cota e quantidade fixa de escritas.

## Reprodução

Para conferir as amostras arquivadas, rode `python3 bench/rls/sync/company/summary.py bench/rls/sync/company/fixed`. Para repetir em Linux com .NET 11, Podman com cgroup v2 e cota de CPU, taskset, Node, cliente PostgreSQL e Python 3, confira antes a topologia das CPUs 1 e 2 com `lscpu -p=CPU,CORE`. Na raiz do repositório, use um ambiente isolado.

```sh
set -e
work=$(mktemp -d)
dotnet publish core/src/Decisao.Core.Api -r linux-x64 -c Release -o "$work/api"
api="$work/api/Decisao.Core.Api"
for i in 0 1 2 3; do
    SYNC_FIXED=1 CATALOG_REVERSE="$((i % 2))" BENCH_CONTROL=sync-company \
        bash bench/access/saturation/run.sh "$api" "$api" limited > "$work/run-$i.jsonl"
done
python3 bench/rls/sync/company/summary.py "$work"
```

As verificações finais ocorrem depois da gravação das amostras. Só considere execuções encerradas com sucesso.

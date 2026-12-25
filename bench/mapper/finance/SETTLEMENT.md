# Investigação da latência da baixa em 24/12/2026

Mantivemos a estratégia híbrida. Nas 1.920 baixas cronometradas, a regressão de 12,2% do primeiro ensaio não se repetiu de forma consistente. A consulta com bloqueio ficou mais rápida no PostgreSQL nos dois perfis. Ambas as versões executaram 20 instruções por baixa, incluindo uma consulta de parcela com bloqueio.

**Ainda há risco sob cota de CPU.** Com o PostgreSQL limitado a um núcleo, o p95 da versão híbrida subiu de 37,13 para 58,10 ms. A variação pareada mudou de −6,41% para +20,43% entre rodadas. Sem cota, até o controle com versões idênticas apresentou diferença pareada de +15,83%. A [medição por etapa](STAGES.md) repetiu o perfil com cópias instrumentadas em host compartilhado. Ainda falta validar em host dedicado.

## Resultados

A é a referência financeira de `afdb8ea1` e B é a versão híbrida. Nos controles, A e B são a versão híbrida. Os tempos estão em milissegundos. Cada célula com dois valores segue a ordem A / B. A última coluna conta os pares em que B teve menor mediana.

| Cenário e rodadas | HTTP p50 | HTTP p95 | SQL total | SQL com bloqueio | Variação pareada | Pares |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Sem cota [1](shared-0.jsonl) [2](shared-1.jsonl) | 16,55 / 16,03 | 83,24 / 73,22 | 8,34 / 7,43 | 0,195 / 0,082 | +0,45% | 12/24 |
| Um núcleo [1](limited-0.jsonl) [2](limited-1.jsonl) | 17,65 / 18,76 | 37,13 / 58,10 | 7,13 / 7,70 | 0,178 / 0,083 | +9,05% | 9/24 |
| Controle sem cota [1](control-0.jsonl) [2](control-1.jsonl) | 17,77 / 19,86 | 35,42 / 37,36 | 7,39 / 8,50 | 0,077 / 0,080 | +15,83% | 8/24 |
| Controle com um núcleo [1](control-limited-0.jsonl) [2](control-limited-1.jsonl) | 19,18 / 20,42 | 43,59 / 49,97 | 8,02 / 7,98 | 0,078 / 0,074 | −0,92% | 13/24 |

## Método

O [cliente](settlement.mjs) usa os mesmos dados sintéticos do [ensaio financeiro](README.md). Em cada bloco, um cliente faz dez baixas sequenciais em parcelas distintas do mesmo título. Todas abatem 30,00 e movimentam 33,00 na conta. O cliente compara as respostas por parcela byte a byte. Depois do bloco, ele confere os dez lançamentos, estorna todos pelo executável que preparou a rodada e verifica o saldo da conta e o valor pago do título. Cada banco termina com 520 revisões de atualização e a lista de parcelas original.

São oito bancos PostgreSQL 18 descartáveis. Cada rodada começa com um bloco de aquecimento por instância e mede 12 pares de blocos com ordem alternada. Na segunda rodada de cada cenário, a preparação e a ordem inicial se invertem. Os dois perfis de CPU usam o mesmo host compartilhado. A cota de um núcleo limita o contêiner do PostgreSQL. A API e o cliente ficam fora dessa cota. O controle A/A inicia duas instâncias independentes do mesmo executável híbrido.

O p50 e o p95 usam as 240 baixas de cada instância por cenário. A variação pareada é a mediana das 24 razões entre as medianas HTTP dos blocos B e A, descontando 100%. Os tempos de SQL são medianas das médias por bloco. O cliente zera `pg_stat_statements` antes de cada bloco e soma planejamento e execução das instruções de primeiro nível de `core_app`, antes das consultas de conferência e dos estornos. Planos reutilizados podem registrar tempo de planejamento zero. O tempo de bloqueio na tabela representa a instrução inteira com `FOR UPDATE`, incluindo a leitura.

O intervalo HTTP inclui a serialização e a descompressão da resposta pelo cliente. A diferença entre HTTP e PostgreSQL inclui rede, driver, mapeamento e processamento da API. O ensaio não isola o custo do mapeador. A comparação entre versões também inclui a mudança no SQL de escopo. A alternância não elimina a variação de carga do host nem a influência da instância usada nos estornos.

## Reprodução

Prepare `before`, `after`, `runner` e `work` conforme a [compilação do ensaio financeiro](README.md#reprodução). Use somente bancos isolados. O [executor](../../access/saturation/run.sh) configura a coleta de planejamento antes de iniciar as APIs.

```bash
set -e
for mode in shared limited control control-limited; do
    a=$before
    quota=shared
    if [[ $mode == control* ]]; then a=$after; fi
    if [[ $mode == *limited ]]; then quota=limited; fi
    for reverse in 0 1; do
        BENCH_CONTROL=settlement BENCH_REVERSE=$reverse bash "$runner" "$a" "$after" "$quota" > "$work/$mode-$reverse.jsonl"
    done
done
python3 bench/mapper/finance/settlement.py "$work"
```

O [verificador](settlement.py) também aceita os arquivos desta pasta ao ser executado sem argumento.

# Diagnóstico de latência dos cadastros com RLS

A [medição inicial da D62](../README.md) exercitava 32 clientes concorrentes apenas no binário novo antes de medir requisições em série. O [cliente](../measure.mjs) fazia três requisições de aquecimento por bloco e alternava as políticas com DDL. O mesmo limite de 20 conexões em ambos os processos não garantia o mesmo histórico de preparação das consultas.

O [teste de carga posterior](../load/README.md) compara os cadastros sob concorrência com 32 empresas e até 128.000 registros sintéticos.

## Método

Usamos os dois executáveis Native AOT Linux x64 preservados localmente antes e depois da D62. O [script](run.sh) cria oito bancos PostgreSQL 18 descartáveis, quatro por cenário. A ordem de inicialização foi anterior/novo nos bancos 1 e 4 e novo/anterior nos bancos 2 e 3 de cada cenário. Cada banco recebeu duas empresas sintéticas, com um registro de cada cadastro por empresa.

- Em `asymmetric`, só o binário novo recebe a carga concorrente inicial. O restante do protocolo já usa os blocos longos do diagnóstico.
- Em `balanced`, ambos recebem a mesma carga concorrente inicial. Também coletamos métricas de duração da API em listeners locais. As comparações de latência usam os binários dentro do mesmo cenário.
- Em cada rodada, `previous` identifica o binário antigo com as políticas novas desligadas. `ready` e `enabled` identificam o binário novo com as políticas desligadas e ligadas. A ordem varia por rodada. A política de cores permanece desligada e os dois binários já enviam o contexto de leitura de cores. Essa rota funciona como controle.
- Cada bloco tem 12 chamadas de aquecimento seguidas de 50 amostras sequenciais. O [coletor](../profile.mjs) confere as respostas e mede 28.800 requisições, incluindo a rodada inicial de cada banco. As três rodadas seguintes totalizam 21.600 amostras. Em cada cenário, são 600 por rota e modo após excluir a primeira rodada inteira.
- A duração HTTP é medida no cliente. A duração da API vem do histograma de [CoreMetrics](../../../../core/src/Decisao.Core.Api/Infrastructure/Http/CoreMetrics.cs), com verificação de 50 observações por bloco. Inclui espera pelo banco. O planejamento e a execução vêm de `pg_stat_statements` para a conta da API após zerar os contadores antes de cada bloco. Esses tempos se sobrepõem. A diferença entre API e SQL inclui rede, pool, driver, serialização e outros custos.
- O tempo de execução de `set_config` nos cadastros inclui a instrução que define as duas chaves. Na sincronização, a mesma instrução também valida o cursor. O tempo dela não permite separar o custo das chaves do custo da validação.

## Reprodução

Para conferir os arquivos registrados, execute na raiz do repositório

```sh
python3 bench/rls/catalog/profile/summary.py
```

Para repetir com Podman e os binários compatíveis, indique os executáveis de antes e depois da D62 e um diretório de saída novo.

```sh
bash bench/rls/catalog/profile/run.sh "$before" "$after" "$out"
```

## Resultados de 25/12/2026

O aquecimento desigual distorceu a comparação inicial. Em cada banco do cenário assimétrico, o PostgreSQL realizou 50 planejamentos para as primeiras 50 sincronizações medidas na versão anterior e 1.060 na nova. Com 32 clientes iniciais nos dois lados, esses números passaram para 1.081 e 1.060 em todos os bancos. O tempo médio de planejamento nesse bloco ficou em 4,119 e 4,089 ms por requisição, respectivamente. A versão nova começou com as políticas ativas em dois bancos e inativas nos outros dois.

Nas rodadas seguintes do cenário equilibrado, cada versão registrou um planejamento por sincronização e zero nas rotas de cadastro. O custo inicial de planejamento se repetiu na versão anterior quando recebeu a mesma carga. Isso é compatível com a preparação de consultas em várias conexões do pool. Os contadores agregados não identificam cada conexão.

### Latência HTTP após aquecimento equilibrado

Cada célula apresenta p50 e p95 em milissegundos. São 600 amostras por célula.

| Rota | Anterior | Nova, políticas desligadas | Nova, políticas ligadas |
|---|---:|---:|---:|
| Centros de custo, lista | 1,769 / 4,179 | 1,764 / 4,309 | 1,919 / 4,772 |
| Centros de custo, detalhe | 1,670 / 3,723 | 1,564 / 3,746 | 1,743 / 4,442 |
| Perguntas, lista | 1,739 / 4,189 | 1,696 / 3,828 | 1,903 / 4,420 |
| Perguntas, detalhe | 1,583 / 3,242 | 1,677 / 3,956 | 1,767 / 3,782 |
| Sincronização | 7,744 / 14,547 | 7,683 / 14,221 | 7,723 / 13,520 |
| Cores, controle | 1,725 / 3,576 | 1,761 / 3,936 | 1,841 / 4,002 |

### Tempo médio na versão nova

Cada par indica políticas desligadas e ligadas, em milissegundos por requisição.

| Rota | API | Planejamento SQL | Execução SQL | Instrução com contexto |
|---|---:|---:|---:|---:|
| Centros de custo, lista | 1,620 / 1,757 | 0 / 0 | 0,285 / 0,343 | 0,012 / 0,014 |
| Centros de custo, detalhe | 1,422 / 1,584 | 0 / 0 | 0,251 / 0,291 | 0,012 / 0,014 |
| Perguntas, lista | 1,509 / 1,724 | 0 / 0 | 0,285 / 0,330 | 0,016 / 0,013 |
| Perguntas, detalhe | 1,470 / 1,574 | 0 / 0 | 0,255 / 0,282 | 0,012 / 0,012 |
| Sincronização | 8,219 / 8,181 | 0,192 / 0,190 | 1,997 / 2,001 | 0,079 / 0,074 |

Com as políticas desligadas, a regressão inicial das listas e da sincronização não se repetiu. O detalhe de perguntas teve mediana maior nos quatro bancos. Com a ativação, a mediana da lista de centros de custo aumentou 0,155 ms e a de perguntas 0,207 ms em relação à mesma API. A rota de controle também variou 0,080 ms. Há variação de carga local e as tabelas são pequenas. O resultado não permite atribuir todo o aumento ao RLS.

Manter a validação por tenant e empresa, o lote atual e o pool de 20. Antes de ampliar o piloto, medir em homologação com cardinalidade e simultaneidade representativas, observando o p95 das listas e do detalhe de perguntas. Separar sempre as primeiras requisições após um pico das medições em regime estável.

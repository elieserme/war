# Npgsql direto e Dapper.AOT no Core

## Resultado de 24/12/2026

Manter o modelo híbrido. Preferir Dapper.AOT em novas leituras tipadas com mapeamento repetitivo quando o código gerado puder ser verificado. Preservar Npgsql direto no CRUD genérico, nos lotes, nos fluxos que exigem controle do leitor e nas consultas atuais que já são simples. O ensaio não sustenta reescrever a API inteira por desempenho.

Foram quatro rodadas ([1](run-0.jsonl), [2](run-1.jsonl), [3](run-2.jsonl), [4](run-3.jsonl)) com o Core em `fd8f6a60`, Linux x64, .NET 11 Native AOT e PostgreSQL 18.7. As 7.040 requisições medidas excluem o aquecimento. As leituras produziram JSON idêntico. Incluindo o aquecimento, os quatro bancos registraram 424 vendas e 42.400 itens sem divergências nos controles de caixa, estoque e custo auditado.

Cada par de valores está na ordem **Npgsql direto / Dapper.AOT**. A vazão é medida em requisições por segundo e as alocações em bytes gerenciados por requisição.

| Cenário | Amostras por versão | p50 (ms) | p95 (ms) | Vazão | Alocações |
|---|---:|---:|---:|---:|---:|
| Produto por ID | 1.200 | 1,346 / 1,380 | 2,652 / 2,832 | 650,04 / 628,08 | 13.924 / 14.548 |
| Página de 100 produtos | 1.000 | 11,638 / 11,684 | 13,689 / 14,223 | 86,85 / 84,44 | 40.836 / 41.444 |
| Financeiro com duas junções | 1.000 | 21,399 / 20,908 | 37,719 / 38,969 | 40,12 / 40,32 | 48.921 / 49.529 |
| Venda com 100 itens | 200 | 226,871 / 223,714 | 273,078 / 270,145 | 4,39 / 4,50 | 2.197.718 / 2.214.553 |
| Relatório com 10 mil movimentos | 120 | 631,487 / 627,853 | 680,287 / 653,746 | 1,56 / 1,60 | 3.748.524 / 3.747.916 |

A busca por ID teve maior vazão com o leitor direto nas quatro rodadas. Nas páginas, vendas e consultas financeiras cada versão liderou duas rodadas. No financeiro a terceira rodada caiu para cerca de 27 requisições/s nas duas versões. O relatório teve maior vazão com o Dapper.AOT em três rodadas. A diferença de mediana no relatório foi inferior a 1%. Os resultados incluem servidor, banco e HTTP locais. As variações entre rodadas limitam extrapolações para produção.

A [verificação dos binários](build.jsonl) confirmou os quatro interceptores de leitura e os dois de venda adicionais. O executável passou de 55.843.568 para 55.982.288 bytes (+138.720 bytes, 0,25%). As quatro leituras caíram de 31 para 10 linhas específicas. O arquivo de consultas de vendas passou de 58 para 53 linhas. O código gerado pelo Dapper.AOT passou de 98 para 745 linhas não vazias. A redução do trabalho manual foi mais expressiva nas projeções simples.

## Escopo

O [gerador](build.py) copia o Core para duas árvores temporárias. Nenhuma rota experimental entra no executável distribuído. As duas versões mantêm Npgsql 11.0.0, Dapper 2.1.100, Dapper.AOT 1.1.0 e a consulta de permissões já existente. O tamanho medido é o custo incremental de ampliar o uso do Dapper.AOT.

- `direct` usa o leitor do Npgsql para as novas consultas e mantém a implementação de vendas do Core.
- `mapper` usa métodos interceptados para as novas consultas e para os dois carregamentos em lote de produtos e meios de pagamento na venda. Preserva a conexão, a transação, os comandos em lote de escrita, o DbUp e os gatilhos.

As [leituras](Reads.cs) usam projeções tipadas sobre o esquema real com autenticação, escopo, SQL, DTOs e serialização JSON comuns. O ensaio de produto por ID busca um registro. A página traz 100 dos 500 produtos após pular 200. A consulta financeira retorna 100 transações com conta e categoria. O relatório retorna 10 mil movimentos com produto e depósito. São consultas experimentais. O teste não mede o CRUD dinâmico de produção, geração de PDF ou o custo de uma reescrita completa da API.

O teste de vendas exercita a rota real `POST /v1/sales-orders`, com 100 produtos distintos, pagamento em dinheiro e conclusão imediata. Cada banco começa com 500 produtos e um caixa. As vendas precedem as leituras. Os totais e custos precisam coincidir com caixa, painel, auditoria, movimentos e saldos. Cada leitura exige a quantidade prevista de IDs distintos e respostas idênticas byte a byte nas duas implementações.

## Método

O [executor](measure.py) usa HTTP local com conexão persistente e uma requisição por vez. Cada rodada usa dois processos Native AOT em um banco PostgreSQL 18 descartável. As versões trocam de porta e de responsabilidade pela preparação da loja a cada rodada. Para cada cenário há três requisições de aquecimento por versão seguidas de dez blocos que alternam a ordem de execução. A vazão divide o número de requisições pelo tempo HTTP somado. O p50 é a mediana e o p95 usa a posição `ceil(0,95 × n)` nos tempos agrupados. O tempo vai do envio até a leitura completa da resposta, sem a validação posterior no cliente.

A alocação por requisição é a mediana das médias de cada bloco. O contador `GC.GetTotalAllocatedBytes(true)` inclui toda a memória gerenciada alocada pelo processo durante o bloco. Descontamos o custo mediano de uma leitura adicional do contador. Há ruído de tarefas em segundo plano. Essa métrica não representa memória residente, pico ou consumo exclusivo do mapeador.

## Reprodução

Os números arquivados usam o Core anterior à adoção de Dapper.AOT no extrato e na DRE. A instrumentação depende da estrutura original das consultas de vendas. Os comandos abaixo preparam o Core de `fd8f6a60` e os scripts do ensaio em uma cópia temporária. Para comparar versões do Core atual, veja o [ensaio de caixas](../checkouts/README.md).

Na raiz, usar Linux x64, SDK especificado por `core/global.json`, pré-requisitos de Native AOT, Python 3, Podman, cliente PostgreSQL, OpenSSL e curl. Reservar as portas 18432 e 18433 em ambiente de teste isolado. Os executáveis experimentais expõem rotas de medição e não devem ser publicados.

```bash
set -e
work=$(mktemp -d)
mkdir "$work/reference"
git archive fd8f6a60 core | tar -x -C "$work/reference"
git archive afdb8ea1 bench | tar -x -C "$work/reference"
cd "$work/reference"
python3 -B bench/mapper/build.py "$work"
for mode in direct mapper; do
    (cd "$work/$mode" && dotnet publish src/Decisao.Core.Api -c Release -r linux-x64 \
        -p:EmitCompilerGeneratedFiles=true -o "$work/out-$mode")
done
python3 -B bench/mapper/check.py "$work" > "$work/build.jsonl"
for round in 0 1 2 3; do
    REVERSE_MAPPER=$((round%2)) bash bench/audit/run.sh mapper "$work" > "$work/run-$round.jsonl"
done
python3 -B bench/mapper/summary.py "$work"
```

A [verificação](check.py) conta interceptores gerados e linhas não vazias. As linhas de leitura contam apenas os dois ramos de implementação, excluindo SQL e DTOs compartilhados. Para vendas conta o arquivo `SaleLookups.cs` completo. O [resumo](summary.py) sem argumentos processa os dados arquivados.

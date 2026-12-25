# Carga concorrente nos cadastros da D62

Ensaio local em 25/12/2026 com o mesmo executável Native AOT Linux x64 da D62, pool de 20 conexões, PostgreSQL 18 em Podman e recursos compartilhados com o gerador de carga. São dados sintéticos em dois bancos descartáveis. Não houve teste em homologação externa ou em produção.

## Método

- O [cliente](measure.mjs) cria 32 empresas com tenants distintos e um usuário proprietário por empresa pela API. Insere dados sintéticos via SQL com os gatilhos habilitados e executa `ANALYZE`. Cada empresa começa com 100 centros de custo e 100 perguntas. A segunda fase aumenta cada cadastro para 2.000 linhas, totalizando 128.000 registros de negócio no banco.
- A mesma instância da API atende todos os níveis de carga. O cliente alterna 1, 8 e 32 requisições simultâneas, sem pausa entre chamadas. Cada sessão pertence a uma empresa e o índice da requisição determina a sessão e a rota. As sessões e os cinco tipos de leitura têm a mesma frequência em cada bloco.
- A lista solicita a segunda página de 25 itens ordenada por nome ou pergunta. O detalhe usa o primeiro item da página da empresa. A primeira página da sincronização tem limite de 100 alterações. É uma mistura de leitura com 20% de sincronizações iniciais. Não mede sincronização incremental, gravações concorrentes ou uma distribuição real de tráfego.
- As políticas das duas tabelas mudam juntas. A conta operacional deve enxergar zero linhas sem contexto quando o RLS está ativo. O cliente verifica os totais e a empresa das linhas de referência, compara cada resposta com os bytes esperados e exige HTTP 404 ao buscar o detalhe de outra empresa. Um erro interrompe o ensaio.
- Cada combinação tem 640 chamadas de aquecimento e 960 medidas por bloco. A ordem das políticas e da concorrência se inverte na segunda rodada e no segundo banco. A base menor vem primeiro em ambos. São quatro blocos por combinação, 3.840 medições por cenário e 768 por rota. A coleta de `pg_stat_statements` começa após o aquecimento e inclui apenas o papel da API.
- Os percentis são calculados sobre as amostras individuais. A vazão divide o total de respostas pelo tempo somado dos blocos. As durações do PostgreSQL são médias por requisição HTTP, somadas entre as instruções de uma mesma chamada. Com concorrência, os tempos de diferentes requisições podem se sobrepor.

## Reprodução

Na raiz do repositório, execute `python3 bench/rls/catalog/load/summary.py` para validar e consolidar os arquivos registrados. Para repetir, use Podman e defina `api` com o caminho do binário publicado da D62.

```sh
set -e
out=$(mktemp -d)
for i in 0 1; do
    CATALOG_REVERSE="$i" BENCH_CONTROL=catalog-load \
        bash bench/access/saturation/run.sh "$api" "$api" shared > "$out/run-$i.jsonl"
done
python3 bench/rls/catalog/load/summary.py "$out"
```

## Resultados

Foram 46.080 leituras medidas e 30.720 de aquecimento. As respostas conferiram com as referências em ambos os bancos. As 1.024 tentativas cruzadas de detalhe retornaram 404. Os testes SQL sem contexto, com RLS habilitado, não retornaram linhas para a conta da API.

| Registros por cadastro e empresa | Clientes | Req/s sem RLS | Req/s com RLS | p95 sem RLS (ms) | p95 com RLS (ms) |
|---:|---:|---:|---:|---:|---:|
| 100 | 1 | 317 | 304 | 8,8 | 9,0 |
| 100 | 8 | 737 | 786 | 31,0 | 29,4 |
| 100 | 32 | 924 | 767 | 84,8 | 108,0 |
| 2.000 | 1 | 161 | 159 | 14,6 | 14,0 |
| 2.000 | 8 | 418 | 409 | 47,1 | 45,8 |
| 2.000 | 32 | 537 | 490 | 125,4 | 138,6 |

### Detalhamento com 2.000 registros e 32 clientes

| Rota | p95 sem RLS (ms) | p95 com RLS (ms) |
|---|---:|---:|
| Centros de custo, lista | 88,2 | 92,2 |
| Centros de custo, detalhe | 55,1 | 62,5 |
| Perguntas, lista | 91,8 | 98,0 |
| Perguntas, detalhe | 52,8 | 60,5 |
| Sincronização inicial | 156,0 | 170,4 |

Neste cenário a vazão caiu em três de quatro comparações pareadas. As variações foram +7,0%, −20,3%, −5,5% e −13,5%. A média de execução SQL por chamada HTTP subiu de 13,807 para 14,478 ms e a de planejamento de 0,453 para 0,633 ms. Com 100 registros e 32 clientes, a vazão caiu nas duas comparações do primeiro banco e subiu nas duas do segundo. Há variabilidade suficiente para exigir repetição em infraestrutura representativa antes de estimar capacidade.

Com as políticas ativas e 2.000 registros, passar de 8 para 32 clientes elevou a vazão de 409 para 490 req/s e triplicou o p95. Os tempos incluem disputa por CPU e pelo pool. A medição agregada não identifica quanto tempo cada chamada esperou por conexão. A sincronização inicial teve o maior p95 em todos os cenários. Antes de ampliar a D62, medir separadamente a espera por conexão, os planos de paginação e a apresentação das entidades em `/v1/sync/changes`. Preservar os filtros, a auditoria e os cursores.

O [diagnóstico da primeira página](../../sync/README.md) detalha a aquisição de conexões, as instruções SQL, a serialização e os planos com índice experimental.

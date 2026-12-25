# Sincronização com três CPUs para o banco e proporção fixa de escritas

## Resultados de 25/12/2026

Nos quatro bancos foram medidas 60.036 leituras, 8.195 atualizações e 8.171 exclusões lógicas. As verificações de isolamento, retomada, duplicação, conteúdo e auditoria passaram. Cada par mostra o resultado sem e com o índice experimental, nessa ordem. A vazão inclui todas as operações HTTP.

| Clientes | Escritas | Req/s | p95 GET (ms) | p95 PUT (ms) | p95 DELETE (ms) | CPU do banco (ms/operação) | WAL (bytes/escrita) |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 8 | 5% | 319 → 286 | 40,9 → 48,0 | 32,3 → 39,6 | 29,9 → 39,2 | 7,89 → 5,45 | 1.934 → 2.162 |
| 8 | 20% | 240 → 246 | 53,4 → 66,4 | 35,9 → 43,4 | 36,1 → 47,3 | 9,27 → 5,88 | 2.051 → 2.153 |
| 8 | 40% | 266 → 252 | 54,4 → 78,5 | 34,8 → 50,5 | 37,0 → 53,8 | 7,80 → 5,77 | 2.023 → 2.243 |
| 32 | 5% | 261 → 269 | 179,1 → 222,3 | 142,1 → 168,3 | 154,7 → 169,8 | 9,46 → 5,58 | 1.913 → 2.188 |
| 32 | 20% | 226 → 226 | 229,6 → 296,0 | 187,7 → 229,4 | 186,4 → 229,7 | 10,24 → 6,58 | 1.851 → 2.199 |
| 32 | 40% | 266 → 296 | 131,6 → 135,0 | 232,9 → 261,4 | 240,9 → 262,4 | 8,40 → 5,82 | 1.956 → 2.315 |

### Variação do p95 de leitura por banco em ms

| Clientes | Escritas | Banco 1 | Banco 2 | Banco 3 | Banco 4 |
|---:|---:|---:|---:|---:|---:|
| 8 | 5% | 47,0 → 60,3 | 36,2 → 33,4 | 29,3 → 32,3 | 41,4 → 49,5 |
| 8 | 20% | 62,7 → 56,9 | 44,7 → 41,2 | 53,3 → 42,4 | 47,9 → 94,4 |
| 8 | 40% | 53,4 → 65,4 | 46,8 → 40,5 | 59,2 → 41,6 | 57,5 → 147,5 |
| 32 | 5% | 220,9 → 165,6 | 147,1 → 125,0 | 160,0 → 130,9 | 143,7 → 366,5 |
| 32 | 20% | 303,6 → 270,5 | 194,2 → 174,9 | 185,8 → 139,4 | 184,1 → 448,2 |
| 32 | 40% | 145,1 → 117,9 | 117,3 → 137,1 | 121,3 → 117,7 | 135,3 → 199,5 |

A CPU do banco por operação caiu entre 26% e 41% nos agregados e em 22 das 24 comparações individuais. O WAL médio por escrita aumentou entre 5% e 19%. O banco usou de 69% a 84% da cota sem o índice e de 48% a 57% com ele. A API usou de 85% a 92% de um núcleo nos cenários agregados.

O p95 de leitura caiu em 14 das 24 comparações individuais, mas subiu nos seis agregados. O quarto banco teve aumentos em todos os perfis. As amostras foram preservadas. O ensaio não isola a causa dessa variação. O índice segue experimental. Para decidir sobre a migração, medir a API com mais de um núcleo e alternar a ordem dos índices em pares de janelas próximas sob carga representativa de homologação.

A [comparação de afinidade da API](../cpu/README.md) mede uma, duas e quatro CPUs e separa os custos internos de sincronização.

## Método

A [série anterior](../fixed/README.md) atribuiu dois clientes às escritas. Para separar a proporção de escritas da quantidade de clientes, o [ensaio](../measure.mjs) agora distribui operações entre todos os clientes. A cada requisição emitida, o total de escritas deve ser a parte inteira do número de requisições multiplicado pela fração desejada. As escritas alternam PUT e DELETE em perguntas distintas da mesma empresa. As leituras consultam a primeira página de 100 itens da sincronização desktop.

Cada banco combina 8 e 32 clientes com 5%, 20% e 40% de escritas, com e sem o índice parcial experimental em `service_order_question (tenant_id, company_uuid, updated_at, id)` para linhas com `deleted_at is null and updated_at is not null`. Os bancos 2 e 4 invertem a ordem dos cenários e dos índices. São 48 janelas de seis segundos em quatro bancos PostgreSQL 18 descartáveis. Cada janela usa uma empresa ainda intacta com 2.000 perguntas, entre 32 empresas sintéticas. Não há VACUUM manual. O RLS da D62 permanece ativo durante as medições.

O [executor](../../../../access/saturation/run.sh) confere a cota de 30 ms de CPU por 10 ms de tempo decorrido para o banco, equivalente a três CPUs. O cliente fica na CPU lógica 1 e o Core Native AOT na CPU lógica 2, em núcleos físicos distintos nesta máquina. O pool tem 20 conexões. O sistema operacional distribui o banco pelos processadores disponíveis. Os núcleos não são exclusivos.

Cada cliente aguarda a resposta antes de pedir outra operação. Após pelo menos 128 leituras de aquecimento, o ensaio zera as estatísticas SQL. A vazão divide o total de operações pela duração incluindo a conclusão das últimas requisições. Os percentis reúnem as latências individuais dos quatro bancos. As verificações de conteúdo, acesso cruzado, retomada repetida pelo cursor, exclusão lógica e auditoria seguem o [ensaio na mesma empresa](../README.md). A soma de WAL considera os comandos UPDATE de perguntas, incluindo as exclusões lógicas.

A comparação entre índices dentro da mesma combinação de clientes e escritas mantém a carga proporcional. Os resultados da série anterior também refletem uma distribuição diferente de operações, o que impede atribuir a diferença entre séries exclusivamente à CPU.

## Reprodução

Para analisar as amostras salvas, rode `python3 bench/rls/sync/company/summary.py bench/rls/sync/company/mix`. O [resumo](../summary.py) verifica os cenários e as proporções. A coluna `PG_quota%` usa três CPUs como denominador. As colunas `PG_CPU%` e `API_CPU%` usam uma CPU. Os quatro últimos valores de cada linha são os p95 de leitura por execução, em milissegundos.

Para repetir em ambiente Linux isolado, use os [pré-requisitos da série anterior](../fixed/README.md#reprodução) e execute na raiz do repositório.

```sh
set -e
work=$(mktemp -d)
dotnet publish core/src/Decisao.Core.Api -r linux-x64 -c Release -o "$work/api"
api="$work/api/Decisao.Core.Api"
for i in 0 1 2 3; do
    SYNC_MIX=1 SYNC_FIXED=1 CATALOG_REVERSE="$((i % 2))" BENCH_CONTROL=sync-company \
        bash bench/access/saturation/run.sh "$api" "$api" limited > "$work/run-$i.jsonl"
done
python3 bench/rls/sync/company/summary.py "$work"
```

Somente execuções encerradas com sucesso incluem todas as verificações, pois as últimas validações ocorrem depois da coleta das latências.

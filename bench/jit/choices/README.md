# Escolha do acesso a dados no Core

Veja também a [comparação do mesmo Native AOT com o Go arquivado](../../results/go-vs-aot-5aebab86/README.md).

Ensaio local do Core `5aebab86` em .NET 11 com PostgreSQL 18. As variantes ficam fora da solução ativa. Consulte as [tabelas](RESULTS.md), os [dados de HTTP e CPU](reads.jsonl), o [perfil SQL](profile.jsonl) e as [vendas](writes.jsonl).

## O que muda em cada comparação

| Nome | Implementação |
|---|---|
| native | Core de referência Native AOT, DbUp e SQL atual |
| dapper | Mesmo código com PublishAot desligado. Mantém Dapper.AOT e os caminhos Npgsql do Core |
| pooled | [Protótipo JIT com pool](../README.md), EF parcial com mecanismo CRUD genérico |
| direct | Páginas simples e detalhes de produtos e categorias com LINQ compilado, projeções tipadas e AsNoTracking. Ignora o mecanismo de leitura genérico, a montagem de filtros SQL e a criação de CrudRecord nessas rotas. Reutiliza metadados, formatação de campos e autorização |
| shared | Mesmo binário de direct usando uma conexão do pool para a consulta de acesso e a leitura, com TRIAL_SHARED=1. As consultas permanecem separadas, com verificação de sessão, vínculo e permissões a cada chamada |

A comparação dapper/native mede o efeito da publicação JIT nesse código. Direct/pooled mede em conjunto a especialização da leitura e a compilação das consultas de página. Shared/direct mede a reutilização da conexão. O perfil de CPU cobre o processo inteiro por rota, sem amostragem de pilhas. O tempo do PostgreSQL vem de pg_stat_statements. Uma chamada SQL de acesso inclui a consulta a membership_role e suas subconsultas. O tempo restante inclui rede, pool, espera, runtime e cliente. Não é possível atribuí-lo integralmente ao EF.

A [geração](prepare.py) usa o [modelo de código](Direct.cs) para preservar a ordem dos campos. O teste direto cobre GETs específicos. Criação, alteração, exclusão e restauração continuam no protótipo anterior. Consultas com filtros especiais, incluindo a busca por `pro`, seguem em SQL. O experimento não autoriza generalizar os handlers especializados para entidades com outros filtros ou regras de visibilidade.

## Verificações

Compilação Release das duas variantes novas sem avisos ou erros. OpenAPI idêntico e teste Python das rotas aprovado nas três execuções. Com as nove políticas de RLS forçadas, passaram 86 casos selecionados em dapper e 89 em cada modo do binário especializado, incluindo acesso, revogação, escopo, produtos, autorização de campos, JSON e banco. A seleção não substitui a suíte completa antes de integrar uma mudança. Nos ensaios de desempenho as políticas opcionais permaneceram inativas em todas as variantes.

## Como medimos

O [cliente](measure_choices.py) criou uma base por variante no mesmo servidor, com o [preparo comum](../../go-core/measure.py). Conferiu o corpo das páginas de produtos e categorias, uma página vazia de produtos e um detalhe, normalizando UUIDs, além dos totais das listas. As leituras usaram oito clientes, 100 produtos, 20 categorias e cinco rodadas com ordem inicial rotativa. Cada janela durou dois segundos após aquecimento. Compare as razões dentro de cada rodada, pois a carga da máquina variou. A mediana das razões pode até mudar de sinal em relação à divisão das medianas.

O primeiro cliente de preparação ficou ocioso durante as leituras e perdeu a conexão ao iniciar o perfil. Nenhuma amostra SQL foi aproveitada dessa tentativa. A fase de perfil e vendas foi executada em bases novas após separar as fases e reabrir as conexões HTTP. O perfil sequencial usa 20 aquecimentos e 100 chamadas por cenário, com estatísticas do papel da API reiniciadas depois do aquecimento. Os tempos HTTP dessa fase não são os percentis da carga concorrente.

As vendas usam um caixa e duas unidades de um único produto, pagamento em dinheiro e conclusão imediata. As três implementações distintas de vendas recebem dez aquecimentos após a preparação e quatro lotes de 50 operações cada. A ordem é invertida em lotes alternados. Não houve emissão fiscal.

## Reprodução

A partir da raiz, com os [requisitos do piloto](../README.md) e Go para compilar o cliente, prepare um diretório vazio e publique as quatro versões. O [executor](run.sh) cria um PostgreSQL descartável para cada fase. Use um novo diretório a cada medição.

O protótipo injeta código na estrutura do CRUD anterior à divisão em arquivos. Para reproduzir os resultados, prepare a revisão original e os scripts do ensaio em diretório isolado. As operações abaixo leem o histórico do Git e preservam a árvore de trabalho.

```bash
work=$(mktemp -d)
mkdir "$work/reference"
git archive 5aebab86 core | tar -x -C "$work/reference"
git archive 87bf97b7 bench | tar -x -C "$work/reference"
cd "$work/reference"
python3 -B bench/jit/prepare.py "$work/pooled/core"
python3 -B bench/jit/choices/prepare.py "$work" dapper
python3 -B bench/jit/choices/prepare.py "$work" direct
(cd core && dotnet publish src/Decisao.Core.Api -c Release -r linux-x64 -o "$work/native")
for v in dapper direct pooled; do
    (cd "$work/$v/core" && dotnet build tests/Decisao.Core.Api.Tests -c Release && dotnet publish src/Decisao.Core.Api -c Release --no-restore -o "$work/$v/out")
done
(cd bench/load2 && go build -o "$work/load2" .)
bash bench/jit/choices/run.sh "$work" tests
for phase in reads profile; do
    bash bench/jit/choices/run.sh "$work" "$phase" "$work/native/Decisao.Core.Api" "$work/pooled/out/Decisao.Core.Api" "$work/load2"
done
bash bench/go-core/run.sh previous "$work/native/Decisao.Core.Api" "$work/dapper/out/Decisao.Core.Api" "$work/load2" "$work/check" catalog
python3 -B bench/go-core/catalog_summary.py "$work/check"
python3 -B bench/jit/choices/summary.py "$work/results"
```

Para recalcular as tabelas salvas, use `python3 -B bench/jit/choices/summary.py`. Os binários native e pooled são os [já medidos](../RESULTS.md). O cliente é o [load2 da comparação anterior](../../README-go-vs-core-2026-12-25.md). As DLLs novas têm os seguintes hashes SHA-256.

- dapper `eac95d9614594398e82bda3b4a25ce2f9e7f46136638b566e46e4510c6c97bcb`
- direct e shared `b06bfc66734e45f48ed916ca41989521d8904c7e5922f803b56e8df16c339361`

# Escolha da API para os clientes atuais

O [resultado](RESULTS.md) combina o teste dos binários originais com um ensaio em cópias instrumentadas. A [D54](../../docs/architecture/DECISIONS.md) continua vigente. A comparação usa a referência Core `5aebab86` e a árvore Go de `archive/api`. Nunca publique as cópias instrumentadas.

## Contratos e acesso

O [controle](contracts.py) executa os [binários originais](../results/go-vs-aot-5aebab86/README.md). Extrai as operações de cada OpenAPI servido e aplica a normalização do [teste dos clientes](../../core/tests/test_client_routes.py) às matrizes AUDITORIA do Core. Compara método e caminho, sem verificar o comportamento de cada fluxo ou a equivalência de payloads. Os [dados](contracts.json) incluem a lista de operações sem correspondência. Uma ausência pode indicar uma rota diferente ou não documentada.

Em cada banco descartável, o teste lê um produto com o dono sintético, bloqueia o usuário por outra conexão e repete a mesma leitura com o mesmo token imediatamente e após 62 segundos. Simula uma alteração fora do processo. A [implementação Go](../../archive/api/internal/core/access.go) permite invalidar o cache local. Este teste não mede o caminho administrativo que chama a invalidação na mesma instância. O [Core](../../core/src/Decisao.Core.Api/Infrastructure/Security/MembershipReader.cs) verifica o vínculo e a sessão no banco. Tanto o [Go](../../archive/api/internal/core/security.go) quanto o [Core](../../core/src/Decisao.Core.Api/Infrastructure/Security/JwtService.cs) reutilizam a validação do JWT.

## Instrumentação e limites

O [preparo](prepare.py) gera duas cópias descartáveis e acrescenta [rotas no Core](Probe.cs), [rotas no Go](probe.go.txt) e cronômetros no POST genérico. O [executor](load.py) deriva do [benchmark anterior](../go-core/run.sh). Usa PostgreSQL 18.7 local, uma base por API, esquemas próprios, papéis de aplicação, integrações simuladas e políticas opcionais de RLS inativas. O Go recebe o schema declarativo arquivado com migrations desativadas. O Core aplica DbUp. Cada fase parte de bancos vazios. A [carga](measure.py) inclui 100 produtos, 20 categorias, 100 vendas iniciais e um caixa. As fases de venda e leitura usam processos distintos.

| Rota | Trabalho realizado |
|---|---|
| static | JSON fixo de 11 bytes, com middleware HTTP |
| jwt | Mesma resposta após validar o token reutilizado, sem consultar o vínculo |
| access | Mesma resposta após autorização de leitura de produtos conforme cada API |
| raw | Autorização e SKU do produto pelo driver, com pgx ou Npgsql |
| mapped | Mesmo SKU com leitor pgx ou caminho posicional do Core via Dapper.AOT e PgReadBatch |
| full | Detalhe em handler específico, reaproveitando a materialização e apresentação existentes |
| product | Detalhe normal de /v1/products/{id} |
| fresh | Go com cache de acesso novo por requisição, comparado a access do Core |
| uncached | Mesmo controle Go no detalhe especializado, comparado a full do Core |

O caso raw do Core mantém contexto local e filtros de tenant, empresa e exclusão lógica. O Go usa seu discriminador de empresa. O teste de cache novo inclui a criação do cache e a consulta de acesso do Go. Não replica as regras de revogação e assinatura do Core. As diferenças entre cenários não são tempos exclusivos somáveis. O efeito de linguagem, servidor, modelo de dados e regras não pode ser inteiramente separado.

O cliente usa oito conexões concorrentes, janelas de dois segundos após aquecimento e quatro rodadas com ordem alternada das APIs. Cada rodada percorre os cenários na mesma ordem. A variação de carga local afeta as razões. O cliente confere o corpo das sondas antes da medição e o status de todas as chamadas. A razão é a mediana das divisões pareadas. As demais colunas são medianas das janelas. CPU cobre só o processo da API. Não há TLS, carga distribuída ou emissão fiscal.

Nas vendas, um cliente conclui uma venda de duas unidades de um produto, paga em dinheiro. Dez aquecimentos precedem quatro lotes alternados de 50 operações por API. O cliente confere HTTP 201, ID distinto, estado, total, pagamento, vínculo ao caixa e acumulado após cada lote. Os cronômetros internos vão do início do handler até a releitura depois do commit. A última etapa inclui parte da apresentação no Go. A serialização final, os middlewares e o transporte entram no HTTP. Os limites internos são aproximados e os hooks agrupam várias operações. As medições instrumentadas e a [rodada original](../results/go-vs-aot-5aebab86/README.md) são séries separadas.

## Reprodução

Requer Linux x64, Go 1.27.5, SDK .NET 11 com Native AOT, PostgreSQL cliente, Podman, Python 3, OpenSSL e curl. Execute na raiz. Use somente os bancos descartáveis criados pelos scripts. Os clientes de teste alteram a conta sintética. O diretório de trabalho precisa permitir execução de binários.

```bash
work=$(mktemp -d)
python3 -B bench/decision/prepare.py "$work" core
python3 -B bench/decision/prepare.py "$work" go
python3 -B bench/decision/load.py "$work"
(cd "$work/client" && go build -o "$work/load2" .)
(cd "$work/api" && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -mod=readonly -o "$work/go-api" ./cmd/decisao && go mod verify)
(cd "$work/core" && dotnet publish src/Decisao.Core.Api -c Release -r linux-x64 -o "$work/native")
(cd archive/api && CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -mod=readonly -o "$work/original-go" ./cmd/decisao)
(cd core && dotnet publish src/Decisao.Core.Api -c Release -r linux-x64 -o "$work/original")
bash "$work/base.sh" go "$work/original-go" "$work/original/Decisao.Core.Api" "$work/load2" "$work/control"
bash "$work/run.sh" go "$work/go-api" "$work/native/Decisao.Core.Api" "$work/load2" "$work/results"
python3 -B bench/decision/summary.py "$work/results"
```

Para recalcular as tabelas, execute `python3 -B bench/decision/summary.py`. A primeira inicialização do Core instrumentado detectou rotas sem contrato. A versão medida exclui as sondas do OpenAPI e conserva a validação das demais rotas. A publicação produziu o aviso IL2104 já conhecido do Dapper.AOT. Para recuperar downloads incompletos do Go, o cache local recebeu também as versões de locales e go-urn das tags de origem, excluindo submódulos com go.mod próprio. O build manteve o go.sum original e go mod verify confirmou as dependências.

SHA-256 dos binários instrumentados usados nesta série.

- Go `a766d3390be52a6e78283e650afcc5c84b22a443b9f4c97d14466c2ef8621cc5`
- Core `a0059bb55759f43d99df6d43f81c8b2360a60733d3c8d6be95debbaa0a0de1c6`
- Cliente `3a98febf54f94d047821f3248b8d8033e773e51172a509740a8bd212d221205b`

# decisao.net API

A API do ERP, em Go com echo v5 e huma v2 (operações tipadas, OpenAPI gerado), pgx/v5 (pgxpool), sqlc, shopspring/decimal e
go-playground/validator, sobre PostgreSQL 18. As empresas dividem as tabelas de `public`, cada
linha com o seu `tenant_id` (o CNPJ), sob row level security: uma conexão vê só as linhas do
seu `app.tenant_id`. Uma empresa sem uso por 90 dias é avisada e excluída. O schema evolui por
migrations versionadas do [Atlas](https://atlasgo.io) (`atlas.hcl`). Especificação:
`../docs/02-api.md` e `../docs/04-endpoints-e-regras.md`. As APIs anteriores (Quarkus,
ASP.NET Core, Rust) estão em `../docs/DEPRECATED.md`.

## Estrutura

| Caminho | Conteúdo |
|---------|----------|
| `cmd/decisao` | o comando: settings, pool, catálogo de permissões, jobs e o servidor HTTP; `seed-demo`; o GC (`gc.go`) e os perfis de benchmark (`pprof.go`, só com `-tags pprof`) |
| `atlas.hcl`, `db/migrations` | as migrations do Atlas (`atlas.sum` é o hash do diretório): tabelas globais e das empresas, as políticas de row level security |
| `db/queries` | consultas fixas, geradas pelo sqlc em `internal/dbq` |
| `internal/core` | contrato HTTP, problem+json, JSON ordenado (`json.go`, `jsonfast.go`), decimais, ids v7, validação, CRUD genérico (`resource.go`), filtros, histórico, imagens, storage, e-mail, o pool e o `app.tenant_id` de cada conexão (`db.go`) |
| `internal/tenancy` | a retenção das empresas inativas (`retention.go`) |
| `internal/testdb` | o banco dos testes como o de produção: os papéis, as permissões e as migrations |
| `internal/auth`, `users`, `registers`, `util` | autenticação, usuários, convites, perfis, cadastros e utils |
| `internal/stock`, `purchases`, `sales`, `finance`, `serviceorders` | estoque, compras, vendas e caixa, financeiro, OS |
| `internal/dashboard`, `reports` | painel e relatórios (CSV e PDF, `pdf.go`) |
| `internal/docs` | o documento do huma em `/openapi/v1.json` (com o `legacy.json` das rotas ainda no echo) e o Scalar em `/docs` |
| `internal/demo` | `seed-demo`: a empresa de demonstração |
| `internal/server` | montagem do echo, middlewares, health e jobs |
| `Dockerfile`, `docker-compose.yml`, `docker-compose.prod.yml`, `docker/` | a imagem, o compose de dev e o de produção (`../docs/01-visao-geral.md` §6) |

## Rodar

Com Docker (PostgreSQL 18, a API com storage em memória e e-mail no log, e o pgAdmin):

```sh
mkdir -p dev/jwt
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out dev/jwt/jwt-private.pem
openssl rsa -in dev/jwt/jwt-private.pem -pubout -out dev/jwt/jwt-public.pem
docker compose up --build        # migrate (Atlas), depois a API em http://localhost:8080, docs em /docs
                                 # pgAdmin em http://localhost:5050 (sem login, banco já registrado)
```

Dois papéis, nenhum superusuário nem `BYPASSRLS` (`docker/init.sql`): `decisao` é o dono do banco
e roda as migrations; `decisao_app` é o da API, só com as linhas (`select`, `insert`, `update`,
`delete`), e por isso a row level security sempre vale para ela. A API não muda o schema: o
serviço `migrate` dos composes aplica as migrations com o Atlas da própria imagem antes de ela
subir e, em seguida, `decisao privileged` aplica `db/privileged.sql` como superusuário
(`DATABASE_ADMIN_URL`): o que o dono não pode fazer, hoje o `LEAKPROOF` de `search_text` e do
`LIKE`, sem o qual as buscas (`?q=`) não usam os índices trigram sob a row level security. É
idempotente e roda a cada deploy, refazendo o que um restore perde.

Sem Docker para a API (com o banco e o storage do compose, `docker compose up -d migrate storage
storage-init`, ou outros com os papéis e o database de `docker/init.sql`), com o Go de `mise.toml`:

```sh
export DATABASE_URL=postgres://decisao_app:decisao@localhost:5432/decisao
export JWT_PRIVATE_KEY_LOCATION=$PWD/dev/jwt/jwt-private.pem JWT_PUBLIC_KEY_LOCATION=$PWD/dev/jwt/jwt-public.pem
export STORAGE_BACKEND=s3 S3_ENDPOINT=http://localhost:9000 S3_BUCKET=erp-files
export S3_ACCESS_KEY_ID=rustfsadmin S3_SECRET_ACCESS_KEY=rustfsadmin S3_PUBLIC_BASE_URL=http://localhost:9000/erp-files
export MAIL_MOCK=true CORS_ENABLED=true
go run ./cmd/decisao
```

As variáveis de ambiente são as de `../docs/02-api.md` §4, entre elas:

| Variável | Padrão | Uso |
|----------|--------|-----|
| `TENANT_INACTIVE_DAYS` | `90` | dias sem uso até a exclusão (mínimo 15; avisos 14 e 7 dias antes) |
| `TENANT_RETENTION_ENABLED` | `true` | liga o job de retenção (com `JOBS_ENABLED`) |
| `LOG_LEVEL` | `info` | `debug` registra cada requisição |
| `TLS_CERT_FILE`, `TLS_KEY_FILE` | vazias | os PEM da cadeia e da chave: HTTPS com HTTP/2 na própria API, relidos quando mudam; vazias, texto puro com HTTP/1.1 e h2c (`../docs/02-api.md` §18.4) |
| `GOGC`, `GOMEMLIMIT` | `200`, 80% do container | o GC do Go (`cmd/decisao/gc.go`) |

O admin (`../admin`, `npm run dev`) usa esta API em `http://localhost:8080` pelo proxy do Vite.

Uma empresa de demonstração com 90 dias de operação (opções `--cnpj`, `--trade-name`,
`--password`, `--owner-email`, `--email-domain`, `--seed`, `--no-images`;
`../docs/08-roadmap-e-aceite.md` §4):

```sh
go run ./cmd/decisao seed-demo --trade-name "Loja Demo"
docker compose -f docker-compose.prod.yml run --rm api seed-demo     # no servidor
```

Uma mudança no banco é uma migration nova em `db/migrations`, aplicada pelo dono (o Atlas pela
imagem do Docker, sem instalar; `--env local` aponta para o banco do compose e usa um
PostgreSQL 18 descartável no Docker para calcular diferenças):

```sh
atlas="docker run --rm --network host -v $PWD:/w -w /w -v /var/run/docker.sock:/var/run/docker.sock arigaio/atlas:1.3.5-community"
$atlas migrate new nome_da_mudanca --env local    # escreva o SQL no arquivo novo, depois:
$atlas migrate hash --env local                   # atlas.sum de novo (o CI confere)
$atlas migrate apply --env local
```

Uma tabela nova de empresa leva `tenant_id varchar(14) not null default current_setting('app.tenant_id')
references company (id) on delete cascade`, chaves e chaves estrangeiras começando por `tenant_id`, e
a política `tenant_isolation` forçada como as de `db/migrations` (o teste
`TestEveryCompanyTableHasRowLevelSecurity` cobra).

O contrato é o OpenAPI que o huma gera dos tipos Go das operações, servido em `/openapi/v1.json`
(02 §15). Enquanto houver rotas no echo, a descrição delas fica em `internal/docs/legacy.json`, e ao
migrar um módulo os caminhos dele saem dali; o `contract_test.go` confere que o documento servido e as
rotas andam juntos.

Depois de mudar `db/queries` ou as migrations:

```sh
docker run --rm -v "$PWD:/src" -w /src sqlc/sqlc:1.30.0 generate
```

## Testes

`go test ./...`: a integração por HTTP de todos os recursos (`internal/e2e`), o isolamento das
empresas pela row level security (a API com o papel de produção, `internal/testdb`), retenção, contrato OpenAPI (rotas e campos), JSON, expiração de orçamentos, relatórios e a
empresa de demonstração sobre um PostgreSQL embutido (binários em
`~/.cache/embedded-postgres-go`; só Linux: no Windows, rode no WSL).

O teste de fumaça da imagem (`internal/smoke`, `-tags smoke`) roda contra o
`docker-compose.smoke.yml` (PostgreSQL, RustFS, Mailpit e a imagem de `SMOKE_IMAGE`); o CI o
roda antes de publicar a imagem, e os comandos para rodar à mão estão no cabeçalho do compose.

## Produção

`docker-compose.prod.yml` (projeto `decisao-go`) sobe o PostgreSQL 18, as migrations da imagem
(serviço `migrate`, com o dono `DB_USERNAME`) e a imagem que o CI
(`../.github/workflows/api.yml`) publica da `main` como `<DOCKER_USER>/api:latest`, com o papel
`DB_APP_USERNAME` (`DB_APP_PASSWORD` no `.env`).

`API_DOMAIN` é obrigatório no `.env`: o nome pelo qual a API é chamada (`api.decisao.net`;
vários separados por vírgula). Outro `Host` recebe `403 forbidden_host`, fora os `/health*`.
Se um proxy na frente trocar o `Host`, esse nome também entra na lista. O passo a passo do
deploy está em `../docs/01-visao-geral.md` §6.

# decisao.net API

A API do ERP, em Go com echo, pgx/v5 (pgxpool), sqlc, shopspring/decimal e
go-playground/validator, sobre PostgreSQL 18. Cada empresa tem o seu schema PostgreSQL
(`t_<cnpj>`), e uma empresa sem uso por 90 dias é avisada e excluída. Ela substituiu, em
2026-11-01, a API em Rust, que está arquivada em `../archive/backend` com os seus testes de
integração, que agora são os testes de contrato desta. Especificação: `../docs/02-api.md`
(§18 para o que é próprio desta API) e `../docs/04-endpoints-e-regras.md`.

## Estrutura

| Caminho | Conteúdo |
|---------|----------|
| `cmd/decisao` | o comando: settings, pool, migrations, jobs e o servidor HTTP; `seed-demo`; o GC (`gc.go`) e os perfis de benchmark (`pprof.go`, só com `-tags pprof`) |
| `db/migrations/public` | tabelas globais (`0002_tenancy.sql`: schema, último acesso, avisos, `company_deletion`) |
| `db/migrations/tenant` | tabelas de uma empresa, aplicadas em cada schema |
| `db/queries` | consultas fixas, geradas pelo sqlc em `internal/dbq` |
| `internal/core` | contrato HTTP, problem+json, JSON ordenado (`json.go`, `jsonfast.go`), decimais, ids v7, validação, CRUD genérico (`resource.go`), filtros, histórico, imagens, storage, e-mail, o pool e o `search_path` (`db.go`) |
| `internal/tenancy` | migrations por schema e a retenção (`retention.go`) |
| `internal/auth`, `users`, `registers`, `util` | autenticação, usuários, convites, perfis, cadastros e utils |
| `internal/stock`, `purchases`, `sales`, `finance`, `serviceorders` | estoque, compras, vendas e caixa, financeiro, OS |
| `internal/dashboard`, `reports` | painel e relatórios (CSV e PDF, `pdf.go`) |
| `internal/docs` | `openapi.json` embutido, `/openapi/v1.json` e o Scalar em `/docs` |
| `internal/demo` | `seed-demo`: a empresa de demonstração |
| `internal/server` | montagem do echo, middlewares, health e jobs |
| `Dockerfile`, `docker-compose.yml`, `docker-compose.prod.yml`, `docker/` | a imagem, o compose de dev e o de produção (`../docs/01-visao-geral.md` §6) |

## Rodar

Com Docker (PostgreSQL 18, a API com storage em memória e e-mail no log, e o pgAdmin):

```sh
mkdir -p dev/jwt
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out dev/jwt/jwt-private.pem
openssl rsa -in dev/jwt/jwt-private.pem -pubout -out dev/jwt/jwt-public.pem
docker compose up --build        # API em http://localhost:8080, docs em /docs
                                 # pgAdmin em http://localhost:5050 (sem login, banco já registrado)
```

Sem Docker para a API (com o banco e o storage do compose, `docker compose up -d database storage
storage-init`, ou outros com o papel e o database de `docker/init.sql`), com o Go de `mise.toml`:

```sh
export DATABASE_URL=postgres://decisao:decisao@localhost:5432/decisao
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

O contrato é `internal/docs/openapi.json`: uma mudança de rota ou de campo se escreve nele, e o
`contract_test.go` confere que ele e as rotas servidas andam juntos.

Depois de mudar `db/queries` ou as migrations:

```sh
docker run --rm -v "$PWD:/src" -w /src sqlc/sqlc:1.30.0 generate
```

## Testes

- `go test ./...`: schemas, retenção, contrato OpenAPI (rotas e campos), JSON, expiração de
  orçamentos, relatórios e a empresa de demonstração sobre um PostgreSQL embutido (binários em
  `~/.cache/embedded-postgres-go`; só Linux: no Windows, rode no WSL).
- Os testes de integração da API Rust arquivada, contra este binário (precisam do Rust de
  `../archive/backend/mise.toml`):

```sh
go build -o ~/bin/decisao-go ./cmd/decisao
cd ../archive/backend
API_BIN=$HOME/bin/decisao-go cargo test --test api
```

`API_LOG=1` mostra o log da API. Os testes que dependem da API Rust se pulam (`external()`
em `tests/support/mod.rs`).

## Produção

`docker-compose.prod.yml` (projeto `decisao-go`) sobe o PostgreSQL 18 e a imagem que o CI
(`../.github/workflows/api.yml`) publica da `main` como `<DOCKER_USER>/api:latest`. O banco da
API Rust (projeto `decisao-rust`, com `tenant_id`) não serve a esta API e os dados dele não são
migrados; pare aquele stack antes de subir este na mesma porta (`API_PORT`).

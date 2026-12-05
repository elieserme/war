# decisao.net API

A API do ERP, em Go com fiber v3 (fasthttp), pgx/v5 (pgxpool), sqlc, shopspring/decimal e
go-playground/validator, sobre PostgreSQL 18. As empresas dividem as mesmas tabelas, em
`public`, pela coluna `tenant_id` (o CNPJ): cada consulta filtra por ela, e a row level security
do PostgreSQL confere o filtro (`db/security.sql`, `db/privileged.sql`, 02 §6.1). Uma empresa sem uso por 90 dias é avisada e excluída. Especificação:
`../docs/02-api.md` e `../docs/04-endpoints-e-regras.md`. As APIs anteriores (Quarkus,
ASP.NET Core, Rust) estão em `../docs/DEPRECATED.md`.

## Estrutura

| Caminho | Conteúdo |
|---------|----------|
| `cmd/decisao` | o comando: settings, pool, migrations, jobs e o servidor HTTP; `seed-demo`; o GC (`gc.go`) e os perfis de benchmark (`pprof.go`, só com `-tags pprof`) |
| `cmd/dev` | o ciclo de desenvolvimento das tarefas do `mise.toml` (`mise run dev`, `seed`): fora da imagem |
| `db/schema.sql` | a fonte da verdade do schema único: as tabelas globais e as das empresas, com `tenant_id` à frente das chaves e `on delete cascade` para `company` |
| `db/migrations`, `atlas.hcl` | as migrations, escritas pelo Atlas a partir de `db/schema.sql`, e o `atlas.sum` |
| `db/queries` | consultas fixas, geradas pelo sqlc em `internal/dbq` |
| `internal/core` | contrato HTTP, problem+json, JSON ordenado (`json.go`, `jsonfast.go`), decimais, ids v7, validação, CRUD genérico (`resource.go`), filtros, histórico, imagens, storage, e-mail, o pool e a empresa de cada conexão (`db.go`, `Querier.TenantID`), a guarda dos testes (`guard.go`) |
| `internal/tenancy` | a aplicação das migrations e a retenção (`retention.go`) |
| `internal/auth`, `users`, `registers`, `util` | autenticação, usuários, convites, perfis, cadastros e utils |
| `internal/stock`, `purchases`, `sales`, `finance`, `serviceorders` | estoque, compras, vendas e caixa, financeiro, OS |
| `internal/dashboard`, `reports` | painel e relatórios (CSV e PDF, `pdf.go`) |
| `internal/docs` | o OpenAPI em `/openapi/v1.json` (o CRUD gerado dos `Spec`, o resto em `custom.json`) e o Scalar em `/docs` |
| `internal/demo` | `seed-demo`: a empresa de demonstração |
| `internal/server` | montagem do fiber (rotas por `core.Router`), middlewares, listener, health e jobs |
| `Dockerfile`, `docker-compose.yml`, `docker-compose.prod.yml`, `docker/` | a imagem, o compose de dev e o de produção (`../docs/01-visao-geral.md` §6) |

## Rodar

Com o [mise](https://mise.jdx.dev) (instala o Go, o sqlc e o Atlas de `mise.toml`) e o Docker
para o banco, uma vez `mise install`, e depois:

```sh
mise run dev     # PostgreSQL do compose, chaves JWT de dev, a API em http://localhost:8080
                 # (docs em /docs), recompilada e reiniciada a cada mudança do código
mise run seed    # uma empresa de demonstração; a senha é senhademo1
mise tasks       # as outras: test, check, fmt, gen, migration, db, db:stop, db:reset
```

O `mise run dev` (`cmd/dev`) cria `dev/jwt/` na primeira vez e roda a API com storage em
memória, e-mail no log e CORS ligado. Uma escolha local (outra porta, o S3 do compose, outro
banco) vai em `dev/dev.env`, uma `CHAVE=valor` por linha, fora do git; o `dev` a relê sozinho.
Por exemplo, para as imagens no RustFS (`docker compose up -d storage storage-init`):

```sh
STORAGE_BACKEND=s3
S3_ENDPOINT=http://localhost:9000
S3_BUCKET=erp-files
S3_ACCESS_KEY_ID=rustfsadmin
S3_SECRET_ACCESS_KEY=rustfsadmin
S3_PUBLIC_BASE_URL=http://localhost:9000/erp-files
```

Tudo no Docker (PostgreSQL 18, a API com storage em memória e e-mail no log, e o pgAdmin):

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
| `TLS_CLIENT_CA_FILE` | vazia | a CA dos certificados de cliente: com TLS na API, só quem apresenta um certificado dela se conecta de fora do host (o Authenticated Origin Pulls do Cloudflare; `../docs/02-api.md` §18.4) |
| `TLS_CERT_FILE`, `TLS_KEY_FILE` | vazias | os PEM da cadeia e da chave: HTTPS (HTTP/1.1) na própria API, relidos quando mudam; vazias, texto puro HTTP/1.1 (sem HTTP/2: o fasthttp não tem) (`../docs/02-api.md` §18.4) |
| `BILLING_TRIAL_DAYS` | 14 | os dias do teste grátis de uma empresa nova (`../docs/10-plataforma-e-cobranca.md` §3.3) |
| `BILLING_INVOICE_DAYS_BEFORE` | 5 | a fatura sai estes dias antes do fim do período (§3.4) |
| `BILLING_GRACE_DAYS` | 7 | dias de atraso até a empresa ficar somente leitura |
| `EXPO_PUSH_ACCESS_TOKEN` | vazia | o token de acesso da Expo do projeto do app; vazio, o push silencioso aos celulares fica desligado (`../docs/13-mobile-offline.md` §3.4) |
| `EXPO_PUSH_URL` | `https://exp.host/--/api/v2/push/send` | trocada nos testes |
| `MERCADOPAGO_ACCESS_TOKEN` | vazia | o token do Mercado Pago; vazio, o pagamento on-line fica desligado (`503 billing_unavailable`) |
| `MERCADOPAGO_PUBLIC_KEY` | vazia | a chave pública da conta, entregue ao Payment Brick do frontend; vazia, pagamento desligado |
| `MERCADOPAGO_WEBHOOK_SECRET` | vazia | a chave que confere o `x-signature` dos webhooks |
| `MERCADOPAGO_API_URL` | `https://api.mercadopago.com` | trocada nos testes |
| `MERCADOPAGO_NOTIFICATION_URL` | vazia | a URL pública de `/v1/billing/mercadopago/webhook`, posta em cada pagamento; vazia, a do painel do Mercado Pago |
| `PLATFORM_TOTP_KEY` | vazia | a chave (32 bytes, base64) que cifra os segredos TOTP dos operadores da plataforma; vazia, derivada da chave privada do JWT (`../docs/10-plataforma-e-cobranca.md` §3.1) |
| `PLATFORM_OPERATOR_PASSWORD` | vazia | só para `platform-operator`: a senha do operador criado; vazia, uma gerada e mostrada uma vez |
| `GOGC`, `GOMEMLIMIT` | `200`, 80% do container | o GC do Go (`cmd/decisao/gc.go`) |

O admin (`../admin`, `npm run dev`) usa esta API em `http://localhost:8080` pelo proxy do Vite.

Uma empresa de demonstração com 90 dias de operação (opções `--cnpj`, `--trade-name`,
`--password`, `--owner-email`, `--email-domain`, `--seed`, `--no-images`;
`../docs/08-roadmap-e-aceite.md` §4):

```sh
go run ./cmd/decisao seed-demo --trade-name "Loja Demo"
docker compose -f docker-compose.prod.yml run --rm api seed-demo     # no servidor
```

O contrato é o que a API serve em `/openapi/v1.json`, montado ao subir: o CRUD de cada `Spec` se
descreve sozinho (`internal/core/openapi.go`: `Color` como respondido, com o `null` das colunas de
`db/schema.sql`, e `ColorInput` como enviado; um campo novo entra no contrato sem mais nada), e o
resto, as rotas fora do CRUD e o que um gancho acrescenta a um registro, está em
`internal/docs/custom.json`, escrito à mão. O `contract_test.go` reprova uma rota servida e não
documentada, e o contrário; e os testes de `internal/e2e` conferem cada resposta contra o
documento (`internal/testcontract`): uma propriedade que falta, um `null` não declarado ou um
campo não documentado reprovam a execução (`../docs/02-api.md` §15). Os tipos do frontend saem do
documento: `npm run gen:api` em `../frontend`.

Toda consulta de uma tabela de empresa filtra por `tenant_id` (e cada join a traz também, para
usar as chaves `(tenant_id, id)`): o `tenant_id` vem de `tx.Tenant` ou `q.TenantID()`, ou de
`core.Query.BindTenant()` no que um hook acrescenta. Nos testes, `core.TenantGuard` reprova a
execução que rodar um comando sem ele.

## Schema e migrations

`db/schema.sql` é a fonte da verdade das tabelas. Uma mudança de schema se escreve nele, e o
[Atlas](https://atlasgo.io) gratuito (versão no `mise.toml`, sem `atlas login`) escreve a
migration a partir da diferença:

```sh
mise run migration -- <nome>   # db/migrations/<versão>_<nome>.sql e o atlas.sum
mise run migration:validate    # o atlas.sum e o diretório rodando do zero
mise run migration:hash        # o atlas.sum de novo, depois de editar uma migration nova
```

As extensões e as funções (`pg_trgm`, `unaccent`, `search_text`), que o Atlas só compara com
login, ficam em `db/prelude.sql`, escrito à mão e idempotente: a API o aplica antes das
migrations a cada subida. Uma função nova ou mudada vai nele, não no `schema.sql`.

O diff roda num PostgreSQL 18 embutido e descartável (`go run ./cmd/dev atlas`, sem Docker),
com o `prelude.sql` aplicado. O `migrate lint` do Atlas exige o login: revise a migration
gerada antes do commit, e não edite uma já aplicada. A API aplica `db/prelude.sql` e
`db/migrations` sozinha ao subir (`MIGRATE_AT_START`, `internal/tenancy/migrate.go`), na
ordem das versões, e recusa um
`atlas.sum` que não confere. O `TestTheMigrationsMakeTheSchema` compara o banco das migrations
com o de `db/schema.sql` e reprova o que um tem e o outro não, mesmo sem o Atlas instalado.

Depois de mudar `db/queries`, `db/schema.sql` ou `db/prelude.sql`:

```sh
mise run gen                   # sqlc generate, com o sqlc de mise.toml
```

O CI roda `sqlc diff` e reprova um `internal/dbq` que não é o gerado.

## Testes

`mise run test` (ou `go test ./...`; `mise run test -- -run TestNome` para alguns): a
integração por HTTP de todos os recursos (`internal/e2e`), isolamento das empresas (e a guarda
de `tenant_id`), retenção, contrato OpenAPI (rotas e campos), JSON, expiração de orçamentos,
relatórios e a empresa de demonstração sobre um PostgreSQL embutido (`internal/testpg`), no
Linux, no macOS e no Windows, sem Docker: os binários vêm na primeira vez para
`~/.cache/embedded-postgres-go`. `mise run check` é o `go vet` e o `gofmt` do CI.

O teste de fumaça da imagem (`internal/smoke`, `-tags smoke`) roda contra o
`docker-compose.smoke.yml` (PostgreSQL, RustFS, Mailpit e a imagem de `SMOKE_IMAGE`); o CI o
roda antes de publicar a imagem, e os comandos para rodar à mão estão no cabeçalho do compose.

## Produção

`docker-compose.prod.yml` (projeto `decisao-go`) sobe o PostgreSQL 18, duas réplicas da imagem
que o CI (`../.github/workflows/api.yml`) publica da `main` como `<DOCKER_USER>/api:latest` e o
Caddy na frente delas (`docker/caddy/`, o HTTPS por `PROXY_MODE`). O servidor se atualiza
sozinho: `docker/update.sh`, a cada 5 minutos pelo cron (`docker/decisao-update.cron`), baixa a
imagem e, quando ela mudou, recria as réplicas uma por vez, cada uma esperando o healthcheck, sem
parada (instalação e volta a uma versão anterior em `../docs/01-visao-geral.md` §6).

`API_DOMAIN` é obrigatório no `.env`: o nome pelo qual a API é chamada (`api.decisao.net`;
vários separados por vírgula). Outro `Host` recebe `403 forbidden_host`, fora os `/health*`.
Se um proxy na frente trocar o `Host`, esse nome também entra na lista. O passo a passo do
deploy está em `../docs/01-visao-geral.md` §6.

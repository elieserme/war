# backend (Rust, reference)

> **Archived on 2026-11-01, back in `backend/` on 2026-11-04.** The API is the Go one in
> [`../api`](../api) (echo, pgx, one PostgreSQL schema per company), which serves the same
> contract. This Rust API is kept for reference and for its integration tests, which are the
> contract tests of the Go API: `API_BIN=<go binary> cargo test --test api` runs them against
> it (`../api/README.md`). No CI builds, tests or deploys it; the commands below work from
> this folder.

The ERP API in Rust, on axum 0.8, SeaORM 2 (over sqlx 0.9) and PostgreSQL 18: models, endpoints and JSON
contract (problem+json errors, pagination headers, permissions, revisions, trash and restore,
reports in JSON/CSV/PDF) as `../docs` describes them (02 for the API, 03 for the data model,
04 for the endpoints, 09 for the tests).

It replaced the ASP.NET Core API (`../api`, removed on 2026-10-31), which had replaced the
Quarkus one on 2026-10-25. Both are in the git history.

## Multi-tenancy: one schema per company

As in the Go API (`../api`), and with the same migrations, so both run on the same database:

- The global tables (`company`, `custom_user`, `permission`, `user_company`, `refresh_token`,
  `password_reset_token`, `invitation`, `email_outbox`, `schema_migrations`) are in `public`.
- The tables of a company are in its schema, `t_<cnpj in lower case>`, with no `tenant_id`: the
  SQL is the same for every company, and unique keys and ids are per company (a
  `PUT /v1/colors/{id}` from company B with the id of a row of company A creates another row
  in B, and A's row is untouched).
- `src/core/db.rs` picks the schema: every transaction of a company starts with
  `set local search_path to "t_<cnpj>", public` (writes through `Db::begin`, reads through
  `Db::read`, global work through `Db::global`), and the company id is checked before it goes
  into the SQL. The statements (`db::query`, `query_as`, `query_scalar`, `Builder`) take `$n`
  placeholders and run through SeaORM; rows are read with sqlx's `FromRow`.

There is no row level security. Signup creates the company and its owner, then seeds roles,
units, accounts, payment methods, terms, the chart of accounts, document sequences, the head
office and its warehouse inside that company (`src/auth/seeder.rs`), in the same transaction.

## Layout

```
src/
  main.rs      settings, migrations, jobs, the server (graceful shutdown) and seed-demo
  lib.rs       connect, migrate (+ the permission catalog), build_state, app (routes and layers)
  core/        settings, Spec/Field/Record (model.rs), the generic CRUD (resource.rs), documents,
               Tx and the history (audit.rs), access and permissions, JWT and passwords,
               filters, validation, JSON, problem+json, storage, images, mail, jobs, health, OpenAPI
  auth/ users/ registers/ stock/ purchases/ sales/ finance/ service_orders/ reports/ util/
  dashboard.rs
  demo.rs      the seed-demo command (a demonstration company made through the endpoints)
migrations/    0001_core … 0007_service (SQL, embedded in the binary)
tests/
  support/     the PostgreSQL of the run, the API on a free port, the client, stubs of the lookups
  api/         one file per module
```

## Running

You need the Rust toolchain of `mise.toml` (`mise install`, or rustup), a PostgreSQL 16+
server, and an RSA key pair for the JWTs:

```shell
mkdir -p dev/jwt
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out dev/jwt/jwt-private.pem
openssl rsa -in dev/jwt/jwt-private.pem -pubout -out dev/jwt/jwt-public.pem
```

With Docker, a self-signed certificate for HAProxy too:

```shell
mkdir -p dev/tls
openssl req -x509 -newkey rsa:2048 -nodes -days 825 -subj /CN=localhost   -addext subjectAltName=DNS:localhost,IP:127.0.0.1 -keyout dev/tls/key.pem -out dev/tls/cert.pem
cat dev/tls/cert.pem dev/tls/key.pem > dev/tls/site.pem
docker compose up --build        # http://localhost:8080 and https://localhost:8443, docs on /docs
```

The API is reached through HAProxy (`docker/haproxy.cfg`), as in production: HTTPS with HTTP/2
(ALPN), gzip of the text answers above 256 bytes (not PDFs nor images), HSTS on HTTPS, the
request id and the `X-Forwarded-*` headers, and rate limits by client address (`RATE_LIMIT`
requests per 10 s to the whole API, `AUTH_RATE_LIMIT` per minute to signin, signup, the password
endpoints and the acceptance of invitations), answered `429 too_many_requests` as problem+json
with `Retry-After`. In development plain HTTP on 8080 serves the API too, for the web apps;
in production it redirects to HTTPS (`HTTPS_ONLY`). The API itself speaks only HTTP/1.1, without
compression, and is published on no port.

Without Docker for the API (the database of the compose, `docker compose up -d database`, or
another one with the role and database of `docker/init.sql`):

```shell
export DATABASE_URL=postgres://decisao:decisao@localhost:5432/decisao
export JWT_PRIVATE_KEY_LOCATION=$PWD/dev/jwt/jwt-private.pem JWT_PUBLIC_KEY_LOCATION=$PWD/dev/jwt/jwt-public.pem
export STORAGE_BACKEND=memory MAIL_MOCK=true CORS_ENABLED=true
cargo run
```

The migrations run at startup (`MIGRATE_AT_START=true`). The OpenAPI document is at
`/openapi/v1.json`, Scalar is at `/docs`, and health is at `/health`, `/health/live` and
`/health/ready`.

## Production

`docker-compose.prod.yml` runs HAProxy, PostgreSQL 18 and one API instance (512 MB). HAProxy is
the only public service: HTTPS with HTTP/2 on `HTTPS_PORT` (443) with the certificate of
`TLS_DIR/site.pem` (the chain and the key in one file), plain HTTP on `HTTP_PORT` (80) redirected
to it, gzip and the rate limits. Files go to an external S3.

```shell
cp .env.prod.example .env        # database passwords, URLs, S3, SMTP, API_IMAGE
mkdir -p jwt && openssl genrsa -out jwt/private.pem 2048 && openssl rsa -in jwt/private.pem -pubout -out jwt/public.pem
sudo chown -R 1654 jwt           # readable by the app user of the image
mkdir -p tls && cat fullchain.pem privkey.pem > tls/site.pem && sudo chown -R 99 tls   # for the haproxy user
docker compose -f docker-compose.prod.yml pull api   # the image pushed by the CI from main (API_IMAGE)
docker compose -f docker-compose.prod.yml up -d      # or up -d --build, to build it here
docker compose -f docker-compose.prod.yml kill -s USR2 haproxy   # after renewing the certificate
```

`docker/init-prod.sh` creates the database owner (`DB_USERNAME`, not a superuser) on the first
start, when the volume is empty.

## Demo data

`seed-demo` creates a fictitious company with 90 days of operation: 2 stores, 3 warehouses, one
user per role, 30 customers, 8 suppliers, 150 products, 20 services, 15 purchases, 200 sales,
40 service orders and the bills (docs/08 §4). It is safe in production:

- It only adds a new company, and refuses an existing CNPJ or e-mail.
- It runs every operation through the API on the loopback, with the jobs off.
- It deletes the demo e-mails from the outbox, so none is sent.
- It prints the random password once.

```shell
docker compose -f docker-compose.prod.yml run --rm api seed-demo
cargo run -- seed-demo --cnpj DEMO1234000124 --password Demo-2026
```

Options: `--cnpj`, `--trade-name`, `--password`, `--owner-email`, `--email-domain`, `--seed`,
`--no-images`.

## Migrations

The SQL files of `migrations/public` (global tables) and `migrations/tenant` (the tables of a
company) are copies of the ones in `../api/db/migrations`, and a test fails when they differ.
At startup `src/core/migrate.rs` runs them with `sea-orm-migration`, under the advisory lock
1000: the public ones first (history in `public.schema_migrations`), then the tenant ones of
each company behind (`company.schema_version`), one transaction per company. Signup creates the
schema with every tenant migration. A change goes into both APIs as a new file with the next
number; never edit one that has been applied.

The API refuses a database of the old layout (one schema with `tenant_id`, history in
`_sqlx_migrations`). There is no script to copy its data: in development, start over with
`docker compose down -v`.

## Settings

All settings come from environment variables (`src/core/settings.rs`):

| Variable | Default |
|---|---|
| `DATABASE_URL` | `postgres://decisao:decisao@localhost:5432/decisao` (or `Host=...;Port=...;Database=...;Username=...;Password=...`) |
| `DATABASE_MAX_CONNECTIONS`, `DATABASE_ACQUISITION_TIMEOUT` | `20`, `5S` |
| `MIGRATE_AT_START` | `true` |
| `JWT_PRIVATE_KEY_LOCATION`, `JWT_PUBLIC_KEY_LOCATION` | `/run/secrets/jwt-*.pem` |
| `JWT_ISSUER`, `JWT_AUDIENCE`, `JWT_ACCESS_TTL_SECONDS`, `REFRESH_TOKEN_TTL_DAYS` | `https://decisao.net/issuer`, `decisao-clients`, `900`, `30` |
| `INVITE_TTL_HOURS`, `PASSWORD_RESET_TTL_MINUTES` | `72`, `30` |
| `WEB_URL`, `ADMIN_URL`, `CORS_ENABLED` | `http://localhost:5174`, `http://localhost:5173`, `false` |
| `STORAGE_BACKEND` | `s3` (or `memory`), with `S3_BUCKET`, `S3_ENDPOINT`, `S3_REGION`, `S3_ACCESS_KEY_ID`, `S3_SECRET_ACCESS_KEY`, `S3_PUBLIC_BASE_URL`, `S3_FORCE_PATH_STYLE`, `S3_PRESIGN_TTL_SECONDS` |
| `MAIL_MOCK` | `false` (SMTP via `SMTP_HOST`, `SMTP_PORT`, `SMTP_USERNAME`, `SMTP_PASSWORD`, `SMTP_TLS`, `MAIL_FROM`) |
| `EXTERNAL_LOOKUPS_ENABLED`, `BRASILAPI_URL`, `VIACEP_URL`, `IBGE_URL` | `true`, the public services |
| `JOBS_ENABLED` | `true` (mail every 10 s, hourly cleanup and quote expiry, each under an advisory lock) |
| `REPORT_MAX_ROWS`, `REPORT_TIMEOUT_SECONDS`, `REPORT_MAX_CONCURRENT` | `20000`, `60`, `4` |
| `MAX_BODY_BYTES`, `MAX_UPLOAD_BYTES`, `IMAGE_MAX_CONCURRENT` | `11534336` (11 MB, every request body), `10485760` (10 MB, each uploaded file), `4` |
| `PASSWORD_HASH_MAX_CONCURRENT` | `4` (Argon2id hashes at once, 19 MiB each; the others wait) |
| `TENANT_WRITE_MAX_CONCURRENT` | `4` (write transactions of one company at once; the others wait without a connection, up to `DATABASE_ACQUISITION_TIMEOUT`, then 503) |
| `PORT`, `RUST_LOG` | `8080`, `info` |

## Tests

```shell
cargo fmt --check
cargo clippy --all-targets -- -D warnings
cargo test
```

The integration tests start the API on a free port for each test and call it over HTTP. They
start their own PostgreSQL 18 from the embedded-postgres binaries
(`~/.cache/embedded-postgres-go/embedded-postgres-binaries-linux-<amd64|arm64v8>-18.6.0.txz`, by
the machine; `.github/workflows/backend.yml` shows how to download them), or use the superuser
URL in `TEST_DATABASE_ADMIN_URL`, where each run creates its own database. They create a
non-superuser role for the API, as in production, and need `xz` and `openssl`. The embedded
binaries are Linux only: on Windows or macOS, point `TEST_DATABASE_ADMIN_URL` at a server (the
database of the compose works).

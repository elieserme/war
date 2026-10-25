# api

The ERP API on ASP.NET Core 10 and EF Core 10, on PostgreSQL: models, endpoints and JSON contract
(problem+json errors, pagination headers, permissions, revisions, trash and restore, reports in
JSON/CSV/PDF) as `../docs` describes them.

It replaced the Quarkus (Java) API on 2026-10-25, with the same contract. The Java API lived in
this folder until then and is in the git history; "the Java API" below means that one.

## Multi-tenancy: one database with `tenant_id`

Every company shares the same database and schema. Each company table has a `tenant_id` column
(the company's CNPJ), and the API keeps the companies apart by itself:

- `AppDb` puts a query filter `tenant_id = <company of the token>` on every company entity, and
  `SaveChanges` stamps the column on new rows. `Tenancy.InCompany` switches the company when a
  request writes another company's rows (signup, accepting an invitation).
- Raw SQL compares `tenant_id` itself. This covers the reports (`Sql.Rows` refuses a query
  without `@tenant`), row locks (`AppDb.Lock`), document numbers (`AppDb.NextNumber`) and the
  quote expiry job.
- The global tables have no `tenant_id`: `company`, `custom_user`, `permission`, `user_company`,
  `refresh_token`, `password_reset_token`, `invitation` and `email_outbox`. `audit_revision` and
  `audit_record` take a null `tenant_id` for global rows.
- Unique constraints include `tenant_id`, so two companies can each have a color "RED".
- Foreign keys between company tables include `tenant_id` too: `(tenant_id, category_id)` references
  `product_category (tenant_id, id)`, so the database refuses a row that points at another company's
  row even if an endpoint forgets to check it (`TenantForeignKeys`, `Core/TenantKeys.cs`). EF still
  maps the relationships by id; a migration that adds company tables ends with
  `migrationBuilder.Sql(TenantKeys.Apply)`, and `TenantIsolationTest` fails when a key lacks the tenant.
- Ids are UUID v7 and are the primary key of the shared table. The Java API gives each tenant its
  own schema; here, a `PUT /v1/colors/{id}` from company B with an id that already belongs to
  company A answers `409` (Java creates a second row, `201`). A's row is untouched either way.

The first version used PostgreSQL row level security as a second barrier. `RemoveRowLevelSecurity`
drops those policies: in the benchmark against the Java API, the `set_config` on each connection
and the policy checks tripled the database CPU.

Signup creates the company and its owner, then seeds roles, units, accounts, payment methods,
terms, the chart of accounts, document sequences, the head office and its warehouse inside that
company (`Auth/Seeder.cs`).

## Layout

```
src/Decisao.Api/
  Core/        settings, EF model conventions, tenancy, auth, problem+json, Resource<T> (CRUD,
               filters, pagination, revisions, trash), storage, images
  Auth/ Users/ Registers/ Stock/ Finance/ Sales/ Purchases/ Service/ Dashboard/ Reports/ Mail/ Util/
  Demo/        the seed-demo command (a demonstration company made through the endpoints)
  Migrations/  Initial (54 tables), TenantSecurity (the permission catalog, and RLS policies that
               RemoveRowLevelSecurity drops), TenantForeignKeys (tenant_id in the foreign keys), EnumChecks
               (the CHECK constraints of Core/Checks.cs)
tests/Decisao.Api.Tests/   xUnit + WebApplicationFactory on a PostgreSQL 18 of its own
```

## Running

You need the .NET 10 SDK, a PostgreSQL 16+ server, and an RSA key pair for the JWTs:

```shell
mkdir -p dev/jwt
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out dev/jwt/jwt-private.pem
openssl rsa -in dev/jwt/jwt-private.pem -pubout -out dev/jwt/jwt-public.pem
```

With Docker:

```shell
docker compose up --build        # API on http://localhost:8080, docs on /docs
```

Without Docker, create the role and database of `docker/init.sql`, then:

```shell
export DATABASE_URL="Host=localhost;Port=5432;Database=decisao;Username=decisao;Password=decisao"
export JWT_PRIVATE_KEY_LOCATION=$PWD/dev/jwt/jwt-private.pem JWT_PUBLIC_KEY_LOCATION=$PWD/dev/jwt/jwt-public.pem
export STORAGE_BACKEND=memory MAIL_MOCK=true
dotnet run --project src/Decisao.Api
```

The migrations run at startup (`MIGRATE_AT_START=true`). The OpenAPI document is at
`/openapi/v1.json`, Scalar is at `/docs`, and health is at `/q/health`, `/q/health/live` and
`/q/health/ready`.

## Production

`docker-compose.prod.yml` runs PostgreSQL 18 and one API instance (512 MB). There is no HAProxy.
Files go to an external S3, and TLS is handled by the proxy or CDN in front of the server.

```shell
cp .env.prod.example .env        # database passwords, URLs, S3, SMTP
mkdir -p jwt && openssl genrsa -out jwt/private.pem 2048 && openssl rsa -in jwt/private.pem -pubout -out jwt/public.pem
sudo chown -R 1654 jwt           # readable by the app user of the image
docker compose -f docker-compose.prod.yml pull api   # the image pushed by the CI from main (API_IMAGE)
docker compose -f docker-compose.prod.yml up -d      # or up -d --build, to build it here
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
dotnet run --project src/Decisao.Api -- seed-demo --cnpj DEMO1234000124 --password Demo-2026
```

Options: `--cnpj`, `--trade-name`, `--password`, `--owner-email`, `--email-domain`, `--seed`,
`--no-images`.

## Migrations (code first)

```shell
dotnet tool install --global dotnet-ef
dotnet ef migrations add <Name> --project src/Decisao.Api
dotnet ef database update --project src/Decisao.Api      # or let the API apply them at start
```

The history table is `__ef_migrations_history`. A new company entity implements `ITenantEntity`
(or extends `TenantModel`/`ChildModel`), which gives it the `tenant_id` column and the query filter;
end its migration with `migrationBuilder.Sql(TenantKeys.Apply)` to put the tenant in its foreign keys.

## Settings

All settings come from environment variables (or `appsettings.json`):

| Variable | Default |
|---|---|
| `DATABASE_URL` | `Host=localhost;Port=5432;Database=decisao;Username=decisao;Password=decisao` |
| `DATABASE_MAX_CONNECTIONS`, `DATABASE_ACQUISITION_TIMEOUT` | `20`, `5S` |
| `MIGRATE_AT_START` | `true` |
| `JWT_PRIVATE_KEY_LOCATION`, `JWT_PUBLIC_KEY_LOCATION` | `/run/secrets/jwt-*.pem` |
| `JWT_ISSUER`, `JWT_AUDIENCE`, `JWT_ACCESS_TTL_SECONDS`, `REFRESH_TOKEN_TTL_DAYS` | `https://decisao.net/issuer`, `decisao-clients`, `900`, `30` |
| `WEB_URL`, `ADMIN_URL`, `CORS_ENABLED` | `http://localhost:5174`, `http://localhost:5173`, `false` |
| `STORAGE_BACKEND` | `s3` (or `memory`), with `S3_BUCKET`, `S3_ENDPOINT`, `S3_REGION`, `S3_ACCESS_KEY_ID`, `S3_SECRET_ACCESS_KEY`, `S3_PUBLIC_BASE_URL`, `S3_FORCE_PATH_STYLE` |
| `MAIL_MOCK` | `false` (SMTP via `SMTP_HOST`, `SMTP_PORT`, `SMTP_USERNAME`, `SMTP_PASSWORD`, `SMTP_TLS`, `MAIL_FROM`) |
| `EXTERNAL_LOOKUPS_ENABLED`, `BRASILAPI_URL`, `VIACEP_URL`, `IBGE_URL` | `true`, the public services |
| `JOBS_ENABLED` | `true` (mail every 10 s, hourly cleanup and quote expiry, each under an advisory lock) |
| `REPORT_MAX_ROWS`, `REPORT_TIMEOUT_SECONDS`, `REPORT_MAX_CONCURRENT` | `20000`, `60`, `4` |
| `MAX_BODY_BYTES`, `MAX_UPLOAD_BYTES` | `11534336` (11 MB, every request body), `10485760` (10 MB, each uploaded file) |

## Tests

```shell
dotnet test
```

The tests start their own PostgreSQL 18 from the embedded-postgres binaries
(`~/.cache/embedded-postgres-go/embedded-postgres-binaries-linux-<amd64|arm64v8>-18.6.0.txz`, by the machine, or
`EMBEDDED_POSTGRES_TXZ`), or use the server at `TEST_DATABASE_ADMIN_URL`. They create a
non-superuser role for the API, as in production. The suite ports the Java tests
(auth, problems, members, registers, stock, sales, purchases, finance, service orders, reports,
mail cleanup, lookups) and adds `Tenancy/TenantIsolationTest`. That test checks that no table is
left under a policy, that one company never reads or writes another's rows through the API, that
document numbers are per company, that every report run by one company leaves out the other's
rows, and that every foreign key between company tables includes `tenant_id` (the database refuses
a reference to another company's row).

## Differences from the Java API

- PDFs come from QuestPDF instead of JasperReports. They have the same columns, formats
  (`R$ #,##0.00`, `#,##0.###`), header, group subtotals, totals, notes, empty message and page
  footer.
- Tenancy uses a shared schema with `tenant_id` instead of a schema per tenant (see the PUT note above).

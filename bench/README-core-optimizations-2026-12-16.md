# What makes `core/` slower than `api/`, and two fixes measured (2026-12-16)

A follow-up to `README-go-vs-core-aot-2026-12-16.md`, on the same machine and data, with the
Native AOT image of `core/`.

## Where the time goes

`pg_stat_statements` over 2 s of each endpoint on each API (`statements-go-vs-core.txt`): both
APIs send **the same statements**, with **the same execution time**. For example, `product` is
one 0.028 ms query on both, and Go still serves 1.86× the requests. So the gap is not in the SQL.

Two causes:

1. **`core/` has PostgreSQL plan every statement on every request.** pgx prepares statements per
   connection (its default), and PostgreSQL then reuses a plan. Npgsql prepares nothing unless
   told to (`Max Auto Prepare` is 0 by default). With `track_planning` on, Go spends 0 ms planning
   per request and `core/` spends 0.10 ms (`product`) to **2.15 ms** (`dashboard`, as much as the
   execution itself). The connection, the round trip and the server all wait on it.
2. **`/health` called the fiscal worker on every request.** `FiscalWorkerClient` is a typed
   `HttpClient`, so DI creates a new instance per request, and its 5 s ping cache was in
   instance fields. The cache never hit.

The rest is the framework itself: `/health/live` costs 0.167 ms of CPU per request in `core/`
against 0.088 ms in Go.

## The fix (`auto-prepare-and-ping-cache.diff`, 5 lines, now applied)

- `MaxAutoPrepare = 256, AutoPrepareMinUsages = 2` in `AppSettings.BuildNpgsqlConnectionString`;
- the ping cache fields of `FiscalWorkerClient` made `static`.

With the fix, planning per request is 0 on every endpoint (`planning-opt-vs-base.txt`).

## Results (paired, 8 connections)

| Endpoint | fixed / current `core/` | Go / fixed `core/` | Go / current `core/` (earlier run) |
|---|---:|---:|---:|
| health | 1.80× | 1.37× | 2.61× |
| signin | 1.06× | 0.89× | 0.93× |
| openapi | 1.02× | 0.84× | 0.84× |
| products | 1.34× | 0.89× | 1.19× |
| search | 1.72× | 1.09× | 1.78× |
| product | 1.31× | 1.38× | 1.86× |
| categories | 1.27× | 1.19× | 1.51× |
| partners | 1.41× | 1.07× | 1.51× |
| sales | 1.39× | 0.82× | 1.16× |
| titles | 1.35× | 0.94× | 1.26× |
| cash | 1.27× | 0.71× | 0.92× |
| dashboard | 1.52× | 1.21× | 1.91× |
| chart | 1.40× | 1.12× | 1.62× |
| reports | 1.00× | 1.36× | 1.32× |
| service-orders | 1.38× | 0.51× | 0.72× |
| **geometric mean** | **1.33×** | **0.99×** | 1.33× |

The fixed build serves 1.33× the requests of the current one, at 0.81–0.93× the CPU per request
on the endpoints that use the database. It is level with Go overall. (`cash` and
`service-orders` still send smaller bodies than Go, see the AOT README.)

Not applied: `DOTNET_ThreadPool_UnfairSemaphoreSpinLimit=0` with `DOTNET_GCgen0size=0x4000000`
gave 0.95× (`table-knobs.md`).

## Applied to `core/`

Both fixes are in the working tree (`AppSettings.BuildNpgsqlConnectionString` and
`FiscalWorkerClient`). Measured on an AOT image of that tree:

- the same responses as the build before them, byte for byte, on 33 paths: every changed list,
  later pages, filters, past the last page, `/health`, the dashboard
  (`responses-final-vs-old.txt`). The one difference is the order of the keys of
  `serviceOrders` in the dashboard, with the same counts: the query has `group by status` and no
  `order by`, so its row order follows the plan;
- **1.33×** the requests of the build before them (`table-final-vs-old.md`, 4 pairs), from
  1.28× (`categories`, `cash`) to 1.77× (`search`) and 1.83× (`health`), at 0.82–0.94× the CPU
  per request. Responses other than 200: 0.

### `offset`/`limit` stay literals

Binding `offset`/`limit` as parameters was tried and **reverted**. PostgreSQL never uses a
generic (cached) plan when `offset` is a parameter (`prepare` with `offset $2`: 0 generic plans
out of 12; with literals: generic from the 6th execution on). So it plans the page query again on
every request. That build gained only 1.18× on `products` against 1.31× with literals
(`table-params-paging-vs-old.md`). Literals do not churn the 256 statements of a connection
either: with `AutoPrepareMinUsages = 2`, a page asked once is never prepared. Go binds them and
plans this query on every request.

### Before shipping

- A migration that changes a table under a running process can make a cached statement fail once
  (`cached plan must not change result type`). Migrations run at start, before traffic, so only
  instances still running the old version during a rolling deploy are exposed.
- A PgBouncer in transaction mode needs `max_prepared_statements` (1.21+). None is in the repo
  today.

### Found on the way

`GET /v1/stock/lots` answers 500 in every build: it selects `l.manufactured_at` and
`l.expires_at`, and the columns of `stock_lot` are `manufacturing_date` and `expiration_date`
(`StockEndpoints.cs`, the list and the detail).

## Next, not measured

- **Parity bugs that skew the comparison:** the dashboard's top products (no
  `apportioned_discount`, top 10 instead of 5), the low-stock count (no `reserved_quantity`),
  and the missing fields in `cash` and `service-orders`.
- **The remaining gap on light endpoints** (`product` 1.38×, `reports` 1.36×, `health` 1.37×) is
  per-request overhead in the framework. Worth trying:
  - pre-gzip the static payloads (the report catalog, OpenAPI) once instead of on every
    request through `ResponseCompression`;
  - profile the middleware chain per request (request ID, security headers, compression,
    the OpenAPI cache check runs on every request);
  - write list rows from the reader straight into `Utf8JsonWriter`, without the boxed
    `object?[]` of `CrudRecord` (about 740 boxes per product page).

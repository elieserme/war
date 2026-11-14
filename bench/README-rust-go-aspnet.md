# Benchmark: the Rust API vs the Go API vs the ASP.NET Core API, Windows host

- **A, Rust**: `core/` as recovered from `api/rust-no-rls` (axum 0.8 + SeaORM 2 on sqlx,
  mimalloc, gzip by tower-http at its fastest level), Rust 1.100.0, `cargo build --release`
  on MSVC. Tenant by discriminator, explicit `tenant_id` filters, no RLS.
- **B, Go**: `api/` at 8ac2abc7 (fiber v3, pgx/v5), as in `README-go-disc-vs-aspnet.md`.
- **C, ASP.NET Core**: `backend/` with response compression (zstd, br, gzip), as in the
  "Both compressing" section of `README-go-disc-vs-aspnet.md`.

All three hash passwords with Argon2id m=19456 KiB, t=2, p=1, pool 20 connections, and run
with memory storage, mail mock, no jobs (Rust: `TENANT_RETENTION_ENABLED=false`), the same JWT
keys. One Windows laptop, one PostgreSQL 18.6, a database per API.

**Data.** Go and .NET as before (each seeded by its own `seed-demo`). `core/` has no
`seed-demo`, so the Rust database was seeded by the Go seeder (`internal/demo`) driving the
Rust API over HTTP, with its date moves done in the Rust database (the schemas are the same):
every row went through Rust's own rules. The same options: `--cnpj DEMO0731000108 --seed 1
--owner-email dono.bench@demo.decisao.net`, then `--seed 2`…`10`, `--password benchdemo1
--no-images`. Seed 1 gave the same counts as on Go (150 products, 200 sales orders of which 5
cancelled, 11 quotes, 40 service orders…). `vacuum analyze` on the three, the three freshly
started.

**Method.** `paired3.sh`: for each of the 15 endpoints, 6 rounds of one 3 s slice per API at 8
connections, each round in one of the six orders of the three (every order once). Values are
the medians over the 6 slices; Rust/Go and Rust/.NET are the medians of the per-round ratios of
req/s (above 1: Rust faster). CPU is the CPU of the API process per request; peak MB the
median of the slice peaks. load2 sends `Accept-Encoding: gzip`, and all three gzip.

## Results

| Endpoint | Rust req/s | Go req/s | .NET req/s | Rust/Go | Rust/.NET | Rust CPU ms/req | Go CPU ms/req | .NET CPU ms/req | Rust peak MB | Go peak MB | .NET peak MB |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| health | 7172 | 12056 | 6212 | **0.60×** | **1.16×** | 0.502 | 0.228 | 0.464 | 53 | 94 | 299 |
| signin | 65 | 68 | 71 | **0.97×** | **0.93×** | 66.686 | 63.953 | 47.776 | 122 | 256 | 255 |
| openapi | 1208 | 4553 | 5246 | **0.27×** | **0.24×** | 2.311 | 0.195 | 0.200 | 64 | 167 | 207 |
| products | 1727 | 2727 | 1864 | **0.65×** | **0.94×** | 1.971 | 1.102 | 1.827 | 73 | 127 | 226 |
| search | 2038 | 3358 | 1643 | **0.59×** | **1.20×** | 1.515 | 0.719 | 1.893 | 67 | 124 | 226 |
| product | 5118 | 8896 | 4036 | **0.58×** | **1.28×** | 0.679 | 0.328 | 0.895 | 56 | 104 | 221 |
| categories | 2792 | 5136 | 2210 | **0.54×** | **1.21×** | 1.311 | 0.557 | 1.462 | 66 | 123 | 221 |
| partners | 1372 | 2552 | 1282 | **0.53×** | **1.06×** | 2.751 | 1.273 | 2.938 | 63 | 127 | 236 |
| sales | 813 | 1253 | 913 | **0.68×** | **0.90×** | 4.236 | 2.690 | 4.219 | 72 | 133 | 239 |
| titles | 1250 | 1875 | 1274 | **0.67×** | **1.03×** | 2.586 | 1.603 | 2.796 | 71 | 133 | 239 |
| cash | 2052 | 2336 | 2034 | **0.85×** | **1.01×** | 1.728 | 1.486 | 1.510 | 67 | 131 | 263 |
| dashboard | 446 | 632 | 518 | **0.68×** | **0.96×** | 3.699 | 1.563 | 2.425 | 65 | 125 | 237 |
| chart | 3655 | 4918 | 2960 | **0.73×** | **1.20×** | 0.886 | 0.631 | 0.875 | 65 | 131 | 254 |
| reports | 4226 | 12422 | 5042 | **0.33×** | **0.82×** | 1.056 | 0.149 | 0.909 | 66 | 118 | 283 |
| service-orders | 594 | 788 | 600 | **0.78×** | **0.99×** | 6.314 | 5.130 | 6.803 | 86 | 144 | 284 |

Geometric mean of the medians: **Rust/Go 0.60×, Rust/.NET 0.94×**. Responses other than 200: 0.

p50 latency (ms):

| Endpoint | Rust | Go | .NET |
|---|---:|---:|---:|
| health | 1.1 | 0.6 | 1.1 |
| signin | 119.8 | 116.7 | 89.1 |
| openapi | 3.5 | 0.6 | 0.3 |
| products | 4.0 | 2.6 | 3.7 |
| search | 3.5 | 2.1 | 4.4 |
| product | 1.4 | 0.6 | 1.7 |
| categories | 2.5 | 1.3 | 3.2 |
| partners | 5.1 | 2.7 | 5.5 |
| sales | 8.0 | 5.3 | 7.3 |
| titles | 5.4 | 3.6 | 5.4 |
| cash | 3.3 | 2.9 | 3.4 |
| dashboard | 15.8 | 10.6 | 13.5 |
| chart | 1.9 | 1.4 | 2.3 |
| reports | 1.5 | 0.6 | 1.2 |
| service-orders | 10.8 | 8.3 | 10.7 |

Working set after the run: Rust 71 MB, Go 136 MB, .NET 280 MB.

## Reading

- **Go is the fastest on all 15 endpoints**; Rust serves 0.60× its requests (geometric mean),
  at 1.2–2.4× its CPU per request on the reads.
- **Rust and .NET are about even** (0.94×): Rust ahead on the single-record and small reads
  (`product` 1.28×, `categories` 1.21×, `search` 1.20×, `chart` 1.20×), .NET ahead on
  `openapi`, `reports`, `sales`, `products` and `dashboard`.
- **Rust uses the least memory**: 53–86 MB at peak, about half of Go and a quarter of .NET;
  `signin` peaks at 122 MB against 256 (Go and .NET both hold Argon2 memory).
- **`openapi` 0.27× / 0.24×**: Rust builds and gzips the 363 KB document on every request
  (40.9 KB at the fastest level), where Go and .NET send one compressed once at start (17.0 KB
  and 14.2 KB). The same fix as Go's (`core.Precompressed`) would apply.
- **`reports` 0.33×**: the catalog is built per request, as Go did before 54b87573 cached it
  per permission set.
- The gap elsewhere is spread over the request (SeaORM's query building and model mapping,
  serde, sqlx); not profiled. The earlier Rust runs (`run-3way.sh`) were on Linux; this one
  is Rust on Windows/MSVC.

Files: `results/rust-go-aspnet/paired3-rust-go-net.jsonl` (sides a = Rust, b = Go, c = .NET),
`table.md`.

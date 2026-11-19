# Benchmark: the Go API vs the ASP.NET Core API (2026-11-18, `0e004205`)

- **A, Go**: `api/` at `0e004205`, `go build ./cmd/decisao` (Go 1.27.3).
- **B, .NET**: `backend/` at `0e004205`, `dotnet publish -c Release` (.NET 10.0.15 runtime).

One Windows laptop (i5-1035G7, 4 cores/8 threads, 32 GB), one PostgreSQL 18.6 (the
embedded-postgres binaries, `max_connections=200`, `shared_buffers=256MB`), a database per
API, migrated by its own API. Each seeded by its own `seed-demo` with 10 companies
(`--seed 1`…`10 --password benchdemo1 --no-images`, the first `--cnpj DEMO0731000108
--owner-email dono.bench@demo.decisao.net`): the same totals on both (10 companies, 1,700
products, 2,000 sales orders, 400 service orders, 380 partners; 64 MB vs 61 MB), then
`vacuum analyze`. Both freshly started with memory storage, mail mock, jobs off, the same JWT
keys, `LOG_LEVEL=warn`, `API_DOMAIN=localhost`. The load signs in as the owner of the first
company.

Method: `paired.sh`, 15 endpoints × 6 pairs of 3 s slices at 8 connections, the order flipped
every pair; `pairs paired.jsonl a/b` gives the median of the per-pair ratios Go/.NET (above 1:
Go faster, or more CPU per request).

## Results (A = Go, B = .NET)

| Endpoint | Go req/s | .NET req/s | Go/.NET | range | Go p50 ms | .NET p50 ms | Go CPU ms/req | .NET CPU ms/req | Go peak MB | .NET peak MB |
|---|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|
| health | 7169 | 3665 | **2.01×** | 1.74–3.65 | 1.1 | 1.9 | 0.234 | 0.718 | 106 | 183 |
| signin | 48 | 54 | **0.90×** | 0.88–0.98 | 160.4 | 137.0 | 79.3 | 62.6 | 229 | 230 |
| openapi | 1923 | 2671 | **0.72×** | 0.71–0.79 | 2.0 | 1.6 | 0.208 | 0.239 | 306 | 272 |
| products | 1794 | 1281 | **1.40×** | 1.35–1.55 | 3.8 | 5.4 | 1.166 | 1.676 | 139 | 229 |
| search | 2209 | 1358 | **1.63×** | 1.58–1.78 | 3.1 | 5.2 | 0.727 | 1.669 | 132 | 224 |
| product | 5647 | 2569 | **2.21×** | 2.02–2.64 | 1.2 | 2.6 | 0.344 | 0.963 | 117 | 226 |
| categories | 3418 | 1883 | **1.80×** | 1.71–1.87 | 2.0 | 3.6 | 0.591 | 1.153 | 133 | 225 |
| partners | 1633 | 974 | **1.66×** | 1.58–1.75 | 4.1 | 7.3 | 1.396 | 2.846 | 146 | 230 |
| sales | 799 | 470 | **1.72×** | 1.59–1.74 | 8.4 | 15.1 | 3.007 | 4.408 | 160 | 244 |
| titles | 1285 | 777 | **1.64×** | 1.54–1.75 | 5.3 | 9.1 | 1.783 | 2.682 | 147 | 231 |
| cash | 1524 | 1322 | **1.15×** | 1.08–1.17 | 4.5 | 5.3 | 1.621 | 1.611 | 140 | 237 |
| dashboard | 547 | 463 | **1.19×** | 1.03–1.24 | 12.9 | 14.5 | 1.380 | 1.059 | 132 | 244 |
| chart | 3235 | 2820 | **1.14×** | 1.08–1.23 | 2.2 | 2.5 | 0.655 | 0.721 | 135 | 231 |
| reports | 7696 | 2923 | **2.61×** | 2.53–2.91 | 0.7 | 2.2 | 0.160 | 0.978 | 123 | 258 |
| service-orders | 477 | 419 | **1.13×** | 1.12–1.18 | 14.0 | 15.7 | 6.070 | 7.193 | 182 | 290 |

Geometric mean of the medians Go/.NET: **1.45×**. Responses other than 200: 0. CPU is the CPU
of the API process per request (median of the slices); peak MB the median of the peak working
sets of the slices.

## Memory

| | Go | .NET |
|---|---:|---:|
| Working set at the first slice (just started, after warmup) | 105 MB | 168 MB |
| Peak under load, typical endpoint | 117–182 MB | 224–290 MB |
| Peak working set of the whole run | 316 MB | 310 MB |
| Working set after the run, idle | 44 MB | 274 MB |
| Private bytes after the run | 70 MB | 150 MB |

## Reading

- Go serves **1.45×** the requests of .NET and wins 13 of 15. The reads of lists and records
  are 1.4–2.2× faster at half to a third of the CPU per request.
- .NET wins `signin` (0.90×: libsodium's Argon2id against Go's) and `openapi` (0.72×). In the
  earlier run `openapi` was 0.93×; neither process is CPU-bound there (Go 40%, .NET 64% of a core),
  so the limit is elsewhere (likely the size on the wire: .NET's document is precompressed smaller).
- `cash`, `chart`, `dashboard` and `service-orders` are within 1.13–1.19×: their time is mostly
  in PostgreSQL. On `dashboard` .NET uses less CPU per request (1.06 vs 1.38 ms).
- Memory: Go peaks at ~60% of .NET's under load and returns to 44 MB idle; .NET keeps ~270 MB.
  The whole-run peaks are equal (~310 MB): Go's comes from the Argon2 memory of `signin`.
- Compared with `README-go-disc-vs-aspnet.md` (both compressing, 1.54×), the gap narrowed on
  `dashboard` (1.37→1.19×), `chart` (1.60→1.14×) and `service-orders`, after the .NET commit
  `0e004205` (faster lists, stock moves and dashboard), and widened on `sales` (1.34→1.72×).
  Absolute numbers are lower than that run on both sides (laptop clock); compare the ratios.

Files: `results/go-vs-aspnet-2026-11-18/`.

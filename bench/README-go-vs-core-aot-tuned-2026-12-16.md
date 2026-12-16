# Benchmark: the Go API (`api/`) vs the ASP.NET Core Native AOT API (`core/`), after tuning (2026-12-16)

The run of `README-go-vs-core-aot-2026-12-16.md` repeated on the `core/` that has the two fixes of
`README-core-optimizations-2026-12-16.md` (Npgsql auto-prepare, and the fiscal worker ping cache
made static). The machine, the data and the method are the same.

- **A, Go**: `api/` at `408d5e07` (unchanged), `CGO_ENABLED=0 go build -trimpath -ldflags="-s -w"
  ./cmd/decisao` (Go 1.27.5).
- **B, .NET AOT**: `core/` of the working tree, image from `core/Dockerfile` (.NET 10,
  `PublishAot`, `OptimizationPreference=Speed`), built with `-p:CppCompilerAndLinker=clang` because
  the image has no gcc.

Machine: a Windows laptop (i5-1035G7, 4 cores / 8 threads), everything inside the Docker Desktop
WSL2 VM (8 vCPUs, 15.5 GB): PostgreSQL 18.7 (`max_connections=200`, `shared_buffers=256MB`,
tmpfs), both APIs and the load generator in one container. **Read the ratios, not the absolute
numbers.**

Data: Go's `seed-demo`, 10 companies (`--seed 1`…`10 --password benchdemo1 --no-images`, the first
`--cnpj DEMO0731000108 --owner-email dono.bench@demo.decisao.net`: 1,700 products, 2,000 sales
orders, 400 service orders, 78 MB), `vacuum analyze`, copied as the template of one database per
API. Memory storage, mail mock, jobs off, `MIGRATE_AT_START=false`, the same JWT keys,
`LOG_LEVEL=warn`, 20 DB connections and 4 concurrent hashes on both.

Method: `paired.sh`, 15 endpoints × 6 pairs of 3 s slices at 8 connections, the order flipped
every pair.

## Summary

| | Go `api/` | .NET AOT `core/` | Go vs .NET | (before tuning) |
|---|---:|---:|---|---|
| Start, exec → first 200 of `/health/ready` (median of 7) | **85 ms** | 137 ms | 1.6× faster | 87 / 140 ms |
| Start with `MIGRATE_AT_START=true` (already migrated) | **134 ms** | 161 ms | 1.2× faster | 131 / 162 ms |
| First sign-in / first `GET /v1/products` after start | 51 / 4.3 ms | **33** / 4.7 ms | | |
| RSS when ready | **41 MB** | 77 MB | 0.54× | 42 / 77 MB |
| RSS after the first sign-in + list | **62 MB** | 80 MB | 0.78× | |
| Peak RSS under load (max of all slices) | 337 MB | **184 MB** | 1.8× more | 338 / 180 MB |
| RSS at the end of the run | 151 MB | **123 MB** | 1.2× more | 151 / 119 MB |
| Binary (stripped) | **31.2 MB** | 50.3 MB (+0.6 MB `libsodium.so`) | 0.62× | |
| Binary gzipped | **11.5 MB** | 21.6 MB | 0.53× | |
| Image, compressed / on disk | **50.7 / 196 MB** | 71.6 / 260 MB | 0.71× / 0.75× | |
| Throughput, geometric mean of 15 endpoints | 1.00× | 1.00× | **level** | Go 1.33× |
| Throughput, the 11 endpoints with the same response size | **1.07×** | 1× | | Go 1.43× |
| CPU per request, geometric mean | **0.93×** | 1× | | Go 0.79× |
| CPU over the whole run | 714 s for 859k requests | 694 s for 753k requests | | |
| Hand-written source (non-blank lines, excl. tests) | 49,047 in 140 files (+3,190 sqlc-generated, +222 SQL) | **36,568** in 69 files (36,253 in the API) | 1.34× more | |
| Source bytes | **1.74 MB** | 1.89 MB | 0.92× | |
| Comment lines | 3,712 | 520 | | |
| Tests (non-blank lines) | 11,950 in 75 files | 486 | | |
| Routes (OpenAPI paths / operations) | 401 / 502 | 415 / 517 | ≈ parity | |

## Requests per second (A = Go, B = .NET AOT tuned)

| Endpoint | Go req/s | .NET req/s | Go/.NET | range | Go p50 ms | .NET p50 ms | Go/.NET CPU per request | Go peak MB | .NET peak MB | (before tuning) |
|---|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|
| health ¹ | 7113 | 4970 | **1.41×** | 1.15–1.97 | 1.0 | 1.4 | 0.57× | 114 | 133 | 2.61× |
| signin | 71 | 80 | **0.88×** | 0.86–0.90 | 110.3 | 96.1 | 1.22× | 296 | 182 | 0.93× |
| openapi ² | 1827 | 2176 | **0.84×** | 0.82–0.87 | 0.4 | 2.0 | 0.19× | 316 | 108 | 0.84× |
| products | 2437 | 2781 | **0.87×** | 0.85–0.90 | 2.8 | 2.4 | 1.15× | 144 | 109 | 1.19× |
| search | 3006 | 2798 | **1.08×** | 1.03–1.09 | 2.3 | 2.5 | 0.96× | 138 | 115 | 1.78× |
| product | 5818 | 4172 | **1.39×** | 1.30–1.45 | 1.2 | 1.6 | 0.72× | 117 | 112 | 1.86× |
| categories | 4496 | 3687 | **1.23×** | 1.19–1.35 | 1.5 | 1.8 | 0.88× | 135 | 105 | 1.51× |
| partners | 2144 | 1995 | **1.06×** | 1.04–1.13 | 3.2 | 3.5 | 1.11× | 142 | 113 | 1.51× |
| sales | 1161 | 1381 | **0.84×** | 0.81–0.89 | 5.9 | 4.8 | 1.43× | 146 | 118 | 1.16× |
| titles | 1822 | 1926 | **0.94×** | 0.89–0.95 | 3.8 | 3.5 | 1.21× | 147 | 114 | 1.26× |
| cash ³ | 2007 | 2640 | **0.76×** | 0.72–0.91 | 3.4 | 2.6 | 1.69× | 145 | 109 | 0.92× |
| dashboard | 1166 | 973 | **1.19×** | 1.14–1.26 | 5.8 | 7.2 | 0.86× | 145 | 103 | 1.91× |
| chart | 3984 | 3510 | **1.13×** | 1.10–1.14 | 1.7 | 1.9 | 0.95× | 140 | 103 | 1.62× |
| reports | 8961 | 6692 | **1.34×** | 1.16–1.38 | 0.6 | 0.9 | 0.54× | 126 | 107 | 1.32× |
| service-orders ³ | 642 | 1188 | **0.54×** | 0.46–0.55 | 10.4 | 5.6 | 2.65× | 154 | 122 | 0.72× |

Geometric mean Go/.NET: **1.00×** (0.98× without `health`; 1.07× on the 11 endpoints whose
responses match in size). Responses other than 200: 0.

1. Both `/health` now ping the database and the storage only. `core/`'s worker check hits its 5 s
   cache. The rest of the gap is the framework (`/health/live`: 0.167 vs 0.088 ms of CPU).
2. The OpenAPI documents differ: Go 788 KB, .NET 266 KB.
3. `core/` sends smaller bodies on `service-orders` (44 KB vs 93 KB) and `cash` (8.9 KB vs 12 KB):
   its wins there come from sending less.

## Reading

- **Throughput is level.** Each API wins about half the endpoints.
  - `core/` wins the lists, where Go now re-plans its page query every time (it binds
    `offset`/`limit`) and `core/`'s literals get a cached plan: `products` 0.87×, `sales` 0.84×,
    `titles` 0.94×.
  - Go wins the light endpoints, where the framework's per-request cost dominates: `product`
    1.39×, `reports` 1.34×, `health` 1.41×, `categories` 1.23×, `dashboard` 1.19×.
- **CPU**: Go still uses less per request (0.93× in the geometric mean), from 0.19–0.57× on the
  light endpoints to 1.1–1.4× on the lists.
- **Memory**: unchanged by the tuning. `core/` is smaller under load (peak 184 MB vs Go's 337 MB at
  `signin`/`openapi`), Go is smaller at idle (41 MB vs 77 MB).
- **Start, size, code**: unchanged. Go starts in 85 ms vs 137 ms and ships two-thirds the bytes;
  `core/` has a quarter fewer lines.
- What Go could take from this: its page queries bind `offset`/`limit`, so PostgreSQL plans them on
  every request. Literals, as in `core/`, would give them a cached plan (see the optimizations README).

Files: `results/go-vs-core-aot-tuned-2026-12-16/` (`paired.jsonl`, `table.md`, `startup.jsonl`,
`smoke.jsonl`; the start-time probe is `results/go-vs-core-aot-2026-12-16/startt.go`).

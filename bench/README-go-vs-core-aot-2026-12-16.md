# Benchmark: the Go API (`api/`) vs the ASP.NET Core Native AOT API (`core/`) (2026-12-16)

- **A, Go**: `api/` at `408d5e07`, `CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" ./cmd/decisao`
  (Go 1.27.5, fiber v3), the same flags as `api/Dockerfile`.
- **B, .NET AOT**: `core/` of the working tree (uncommitted changes included), image from
  `core/Dockerfile` (.NET 10, `PublishAot`, `OptimizationPreference=Speed`). The working-tree csproj
  forces `gcc` as the linker and the image only has clang, so it was built with
  `-p:CppCompilerAndLinker=clang` added (a copy of the Dockerfile; the repo was not changed).

Machine: a Windows laptop (Intel i5-1035G7, 4 cores / 8 threads), everything inside the Docker
Desktop WSL2 VM (8 vCPUs, 15.5 GB): PostgreSQL 18.7 (`max_connections=200`,
`shared_buffers=256MB`, data in tmpfs), both APIs and the load generator in one container
(`gvc-runner`, from the core image) on the same Docker network. The load generator, the APIs
and PostgreSQL share the 8 vCPUs, so **read the ratios, not the absolute numbers**.

Data: one database seeded by Go's `seed-demo` (10 companies, `--seed 1`…`10 --password
benchdemo1 --no-images`, the first `--cnpj DEMO0731000108 --owner-email
dono.bench@demo.decisao.net`: 1,700 products, 2,000 sales orders, 400 service orders, 380
partners, 72 MB), `vacuum analyze`, then copied as the template of one database per API (`core/`
runs the same migrations as `api/`), so both read the same rows. Both with memory storage, mail
mock, jobs off, `MIGRATE_AT_START=false`, the same JWT keys, `LOG_LEVEL=warn`, 20 DB connections
and 4 concurrent password hashes (both defaults).

Method: `paired.sh`, 15 endpoints × 6 pairs of 3 s slices at 8 connections, order flipped every
pair; `pairs paired.jsonl a/b` gives the median of the per-pair ratios Go/.NET (above 1: Go faster).

## Summary

| | Go `api/` | .NET AOT `core/` | Go vs .NET |
|---|---:|---:|---|
| Start, exec → first 200 of `/health/ready` (median of 7) | **87 ms** | 140 ms | 1.6× faster |
| Start with `MIGRATE_AT_START=true` (already migrated) | **131 ms** | 162 ms | 1.2× faster |
| First `GET /v1/products` after start | 4.2 ms | 4.9 ms | ≈ |
| RSS when ready | **42 MB** | 77 MB | 0.55× |
| RSS after the first sign-in + list | **62 MB** | 80 MB | 0.78× |
| Peak RSS under load (max of all slices) | 338 MB | **180 MB** | 1.9× more |
| RSS at the end of the run | 151 MB | **119 MB** | 1.3× more |
| Binary (stripped) | **31.2 MB** | 50.3 MB (+0.6 MB `libsodium.so`) | 0.62× |
| Binary gzipped | **11.5 MB** | 21.6 MB | 0.53× |
| Image, compressed / on disk | **50.7 / 196 MB** (debian:trixie-slim) | 71.6 / 260 MB (runtime-deps:10.0) | 0.71× / 0.75× |
| Throughput, geometric mean of 15 endpoints | **1.33×** | 1× | Go wins 11 of 15 |
| CPU per request, geometric mean | **0.79×** | 1× | |
| Hand-written source (non-blank lines, excl. tests) | 49,047 in 140 files (+3,190 sqlc-generated, +300 SQL) | **36,560** in 69 files | 1.34× more lines |
| Source bytes | **1.74 MB** | 1.89 MB | 0.92× |
| Comment lines | 3,712 | 514 | |
| Tests (non-blank lines) | 11,950 in 75 files | 486 | |
| Routes in the OpenAPI document (paths / operations) | 401 / 502 | 415 / 517 | ≈ parity |

## Requests per second (A = Go, B = .NET AOT)

| Endpoint | Go req/s | .NET req/s | Go/.NET | range | Go p50 ms | .NET p50 ms | Go/.NET CPU per request | Go peak MB | .NET peak MB |
|---|---:|---:|---:|---|---:|---:|---:|---:|---:|
| health ¹ | 7146 | 2747 | **2.61×** | 2.41–3.13 | 1.0 | 2.5 | 0.23× | 122 | 109 |
| signin | 72 | 78 | **0.93×** | 0.91–0.99 | 109.3 | 99.4 | 1.17× | 297 | 180 |
| openapi ² | 1824 | 2156 | **0.84×** | 0.78–0.89 | 0.4 | 2.0 | 0.18× | 315 | 105 |
| products | 2471 | 2080 | **1.19×** | 1.17–1.21 | 2.7 | 3.3 | 1.02× | 148 | 118 |
| search | 3041 | 1704 | **1.78×** | 1.74–1.83 | 2.3 | 4.0 | 0.82× | 140 | 110 |
| product | 5923 | 3177 | **1.86×** | 1.74–1.89 | 1.2 | 2.2 | 0.62× | 125 | 107 |
| categories | 4507 | 2966 | **1.51×** | 1.49–1.57 | 1.5 | 2.3 | 0.79× | 138 | 104 |
| partners | 2166 | 1430 | **1.51×** | 1.48–1.56 | 3.2 | 4.9 | 0.95× | 143 | 104 |
| sales | 1150 | 989 | **1.16×** | 1.14–1.21 | 5.9 | 7.0 | 1.28× | 148 | 114 |
| titles | 1824 | 1425 | **1.26×** | 1.23–1.31 | 3.8 | 4.9 | 1.06× | 147 | 106 |
| cash ³ | 2024 | 2213 | **0.92×** | 0.87–0.93 | 3.4 | 3.1 | 1.60× | 143 | 104 |
| dashboard | 1242 | 656 | **1.91×** | 1.76–1.94 | 5.5 | 11.1 | 0.65× | 144 | 106 |
| chart | 3996 | 2491 | **1.62×** | 1.55–1.65 | 1.7 | 2.8 | 0.81× | 145 | 102 |
| reports | 8933 | 6663 | **1.32×** | 1.26–1.42 | 0.6 | 0.9 | 0.54× | 127 | 106 |
| service-orders ³ | 638 | 887 | **0.72×** | 0.69–0.72 | 10.5 | 7.9 | 2.47× | 156 | 125 |

Geometric mean Go/.NET: **1.33×** (1.27× without `health`; 1.43× on the 11 endpoints whose
responses match in size). Responses other than 200: 0 (875,827 requests to Go, 588,735 to .NET).
CPU over the whole run: Go 718 s, .NET 630 s, for 1.49× the requests.

Not the same work on every endpoint:

1. `core/`'s `/health` also pings the fiscal worker over HTTP. The worker was not running, so each
   request pays for a refused connection. `api/`'s `/health` has no worker. Compare `/health/ready`
   (start-up table) instead.
2. The OpenAPI documents differ: Go 788 KB, .NET 266 KB. Go serves 3× the bytes at 0.18× the CPU
   (pre-serialized), and the cap is the loopback bandwidth.
3. The bodies are smaller on .NET: `service-orders` 44 KB vs 93 KB and `cash` 8.9 KB vs 12 KB
   (`smoke.jsonl`, `bytes_per_req`). The .NET wins there come from sending less, not from
   running faster; check which fields are missing before reading those rows.

## Reading

- **Go is faster per request**: 1.33× the throughput at 0.79× the CPU per request. It is ahead
  by 1.5–1.9× on the read paths that do the same work (`search`, `product`, `categories`,
  `partners`, `dashboard`, `chart`), and 1.16–1.26× on the larger lists (`products`, `sales`,
  `titles`), where PostgreSQL takes more of the time.
- **.NET uses less memory under load**: its peak is 180 MB, against Go's 297–338 MB, which grows
  at `signin` (the Argon2id memory) and `openapi` (the large document). Go's RSS falls back as
  the GC returns pages (151 MB at the end vs 119 MB). At idle, Go is smaller: 42 MB vs 77 MB.
- **Both start fast**: Go in 87 ms, .NET AOT in 140 ms, and neither has a warm-up (the first
  list takes 4–5 ms on both). On every start .NET logs `Cannot load library
  libgssapi_krb5.so.2` (Npgsql probing for Kerberos, not in `runtime-deps`). It is harmless.
- **Artifacts**: the Go binary and image are about two-thirds the size of the AOT ones.
- **Code**: `core/` does the same 500 operations in about 25% fewer lines, but with longer
  lines (more bytes overall) and very few comments and tests (486 lines vs 11,950).
- The AOT publish still has trim/AOT warnings (IL2104/IL3000 from `OpenAC.Net.*` and
  `System.Configuration.ConfigurationManager`), although `core/README.md` says there are none.

Files: `results/go-vs-core-aot-2026-12-16/` (`paired.jsonl` and `table.md` from the load run,
`startup.jsonl` with 7 starts × 2 APIs × migrate on/off, `smoke.jsonl` with the response sizes,
and `startt.go`, the start-time probe).

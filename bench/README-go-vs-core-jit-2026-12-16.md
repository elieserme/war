# Benchmark: the Go API (`api/`) vs the ASP.NET Core API (`core/`) on the JIT (2026-12-16)

The companion of `README-go-vs-core-aot-2026-12-16.md`, with `core/` published for the JIT
instead of Native AOT. The machine, the data and the method are the same.

- **A, Go**: `api/` at `408d5e07`, `CGO_ENABLED=0 go build -trimpath -ldflags="-s -w"
  ./cmd/decisao` (Go 1.27.5).
- **B, .NET JIT**: `core/` of the working tree, `dotnet publish -c Release -p:PublishAot=false`
  (.NET 10, framework-dependent) on `mcr.microsoft.com/dotnet/aspnet:10.0`, run as `dotnet
  Decisao.Core.Api.dll` with the runtime's defaults (tiered compilation and dynamic PGO on, server
  GC from the Web SDK). Dockerfile: `results/go-vs-core-jit-2026-12-16/jit.Dockerfile`.

Machine: a Windows laptop (i5-1035G7, 4 cores / 8 threads), everything inside the Docker
Desktop WSL2 VM (8 vCPUs, 15.5 GB): PostgreSQL 18.7 (`max_connections=200`,
`shared_buffers=256MB`, tmpfs), both APIs and the load generator in one container. **Read the
ratios, not the absolute numbers.**

Data: Go's `seed-demo`, 10 companies (`--seed 1`…`10 --password benchdemo1 --no-images`, the first
`--cnpj DEMO0731000108 --owner-email dono.bench@demo.decisao.net`: 1,700 products, 2,000 sales
orders, 77 MB), `vacuum analyze`, copied as the template of one database per API. Memory
storage, mail mock, jobs off, `MIGRATE_AT_START=false`, the same JWT keys, `LOG_LEVEL=warn`, 20
DB connections and 4 concurrent hashes on both.

Method: a 1 s smoke pass over all endpoints (which also warms the JIT), then `paired.sh`: 15
endpoints × 6 pairs of 3 s slices at 8 connections, the order flipped every pair.

## Summary

| | Go `api/` | .NET JIT `core/` | Go vs .NET JIT |
|---|---:|---:|---|
| Start, exec → first 200 of `/health/ready` (median of 7) | **86 ms** | 970 ms | 11× faster |
| Start with `MIGRATE_AT_START=true` (already migrated) | **133 ms** | 1,134 ms | 8.5× faster |
| First sign-in after start | **52 ms** | 219 ms | |
| First `GET /v1/products` after start (cold) | **4.7 ms** | 64 ms | 14× faster |
| Second `GET /v1/products` | **1.5 ms** | 3.8 ms | |
| RSS when ready | **42 MB** | 104 MB | 0.40× |
| RSS after the first sign-in + list | **62 MB** | 113 MB | 0.55× |
| Peak RSS under load (max of all slices) | 309 MB | **271 MB** | 1.14× |
| Typical peak RSS on the list endpoints | **120–153 MB** | 183–206 MB | ~0.75× |
| RSS at the end of the run | **140 MB** | 211 MB | 0.67× |
| Deployable app (binary / publish folder) | **31.2 MB**, 1 file | 47.1 MB, 76 files + a 110 MB shared runtime | |
| App gzipped | **11.5 MB** | 18.7 MB (+ runtime) | |
| Image, compressed / on disk | **50.7 / 196 MB** | 119 / 414 MB (`aspnet:10.0`) | 0.43× / 0.47× |
| Throughput, geometric mean of 15 endpoints | **1.28×** | 1× | Go wins 11 of 15 |
| CPU per request, geometric mean | **0.83×** | 1× | |
| Hand-written source (non-blank lines, excl. tests) | 49,047 in 140 files (+3,190 sqlc-generated) | **36,560** in 69 files | the same code as the AOT run |
| Tests (non-blank lines) | 11,950 | 486 | |
| Routes (OpenAPI operations) | 502 | 517 | ≈ parity |

## Requests per second (A = Go, B = .NET JIT)

| Endpoint | Go req/s | .NET req/s | Go/.NET | range | Go p50 ms | .NET p50 ms | Go/.NET CPU per request | Go peak MB | .NET peak MB |
|---|---:|---:|---:|---|---:|---:|---:|---:|---:|
| health ¹ | 7052 | 2452 | **2.88×** | 2.80–6.05 | 1.0 | 2.8 | 0.20× | 123 | 189 |
| signin | 72 | 75 | **0.96×** | 0.93–0.98 | 110.2 | 104.2 | 1.18× | 248 | 269 |
| openapi ² | 1796 | 2128 | **0.83×** | 0.78–0.86 | 0.4 | 2.1 | 0.18× | 244 | 194 |
| products | 2468 | 2226 | **1.11×** | 1.09–1.18 | 2.8 | 3.1 | 1.13× | 147 | 195 |
| search | 3031 | 1755 | **1.71×** | 1.70–1.74 | 2.3 | 3.9 | 0.85× | 140 | 188 |
| product | 5878 | 3393 | **1.74×** | 1.69–1.79 | 1.2 | 2.0 | 0.66× | 120 | 186 |
| categories | 4493 | 3126 | **1.45×** | 1.38–1.48 | 1.5 | 2.2 | 0.84× | 138 | 185 |
| partners | 2180 | 1474 | **1.46×** | 1.39–1.76 | 3.2 | 4.8 | 1.00× | 144 | 185 |
| sales | 1145 | 1033 | **1.11×** | 1.07–1.18 | 5.9 | 6.8 | 1.42× | 147 | 191 |
| titles | 1772 | 1520 | **1.17×** | 1.15–1.21 | 3.8 | 4.6 | 1.18× | 146 | 187 |
| cash ³ | 2003 | 2321 | **0.86×** | 0.83–0.88 | 3.4 | 3.0 | 1.76× | 144 | 183 |
| dashboard | 1257 | 666 | **1.88×** | 1.83–1.95 | 5.6 | 10.9 | 0.64× | 141 | 183 |
| chart | 3954 | 2684 | **1.46×** | 1.42–1.53 | 1.7 | 2.6 | 0.88× | 138 | 183 |
| reports | 9031 | 7273 | **1.24×** | 1.17–1.29 | 0.6 | 0.8 | 0.55× | 126 | 187 |
| service-orders ³ | 639 | 940 | **0.68×** | 0.68–0.70 | 10.5 | 7.4 | 2.76× | 153 | 206 |

Geometric mean Go/.NET JIT: **1.28×** (1.21× without `health`; 1.36× on the 11 endpoints whose
responses match in size). Responses other than 200: 0 (877,229 requests to Go, 609,109 to .NET).
CPU over the run: Go 721 s, .NET 626 s, for 1.44× the requests.

The same caveats as the AOT run:

1. `core/`'s `/health` also pings the fiscal worker over HTTP (not running here, so each request
   pays for a refused connection); `api/`'s does not.
2. The OpenAPI documents differ: Go 788 KB, .NET 266 KB.
3. `core/` sends smaller bodies on `service-orders` (44 KB vs 93 KB) and `cash` (8.9 KB vs 12 KB).
   Its wins there come from sending less.

## Reading, and against the AOT build

- **Steady state**: Go serves 1.28× the requests of the JIT build at 0.83× the CPU per request.
  Against the AOT build it was 1.33× at 0.79×, so in steady state the JIT is about **4% faster
  than AOT** (geometric mean of the ratios of the two runs, derived, not measured head to head).
  This is close to the 7% measured for `backend/` in `README-aspnet-aot-2026-12-16.md` (dynamic PGO).
- **Start-up is where the JIT loses**: about 1 s to become ready against 140 ms for AOT and 86 ms
  for Go. The first requests are slow until tiered compilation catches up: 64 ms for the first
  product list and 219 ms for the first sign-in, against about 5 ms for Go and for AOT.
- **Memory**: the JIT build holds 104 MB at idle (AOT 77 MB, Go 42 MB) and 183–206 MB under
  load, where AOT held 102–125 MB. Unlike AOT, the JIT build uses more memory than Go on every
  endpoint except the two where Go peaks (`signin`, `openapi`).
- **Size**: a framework-dependent publish of 47 MB in 76 files, plus the 110 MB shared runtime,
  gives an image 2.3× Go's compressed size, against 1.4× for the AOT image.
- In short: for this API the JIT buys about 4% more throughput than AOT and pays for it with
  7× the start-up time, about 1.6× the memory and an image 1.7× larger. Go is ahead of both on
  start-up, size and throughput. AOT `core/` is ahead of Go on peak memory under load.

Files: `results/go-vs-core-jit-2026-12-16/` (`paired.jsonl`, `table.md`, `startup.jsonl`,
`smoke.jsonl`, `jit.Dockerfile`; the start-time probe is `results/go-vs-core-aot-2026-12-16/startt.go`).

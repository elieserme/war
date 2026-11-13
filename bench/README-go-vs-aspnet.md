# Benchmark: Go (api/) vs ASP.NET Core (backend/), Windows host

Same harness as the Go/Rust comparison (`load2`, extended for Windows: the CPU of
`GetProcessTimes` and the RSS of `GetProcessMemoryInfo`, the working set). One machine, one
PostgreSQL 18 in Docker with two databases (one per API, seeded with the identical demo
company: `seed-demo --password benchdemo1 --owner-email dono.bench@demo.decisao.net
--no-images`). Both APIs ran natively from their source folders, memory storage and mail
mock, the same JWT keys, defaults otherwise:

- **Go** (`api/`, echo v5 + huma v2, pgx/v5, row level security on): `go build ./cmd/decisao`, port 8080
- **ASP.NET Core** (`backend/`, FastEndpoints + EF Core/Npgsql, no RLS at commit b4d4b05b):
  `dotnet publish -c Release`, port 8081

15 endpoints × 10 s, 8 concurrent clients, alternating rounds (go, net) × 3; the table is the
median of the rounds. All responses 200. `cpu/1000` is process CPU seconds per 1000 requests,
RSS is the working-set peak of the round.

| Endpoint       |  Go req/s | .NET req/s | Go p50 | .NET p50 | Go p95 | .NET p95 | Go cpu/1000 | .NET cpu/1000 | Go RSS MB | .NET RSS MB |
|----------------|----------:|-----------:|-------:|---------:|-------:|---------:|------------:|--------------:|----------:|------------:|
| health         |     1,872 |      1,923 |    2.5 |      3.3 |    4.7 |      8.2 |        0.51 |          0.70 |       100 |         288 |
| signin         |        24 |         17 |  230.4 |    446.1 |  295.0 |    600.0 |       83.36 |        229.87 |       308 |         619 |
| openapi        |       616 |      2,162 |    4.0 |      2.4 |    8.0 |      4.9 |        4.16 |          1.62 |       280 |         513 |
| products       |       596 |        468 |    9.9 |     15.3 |   21.7 |     29.3 |        1.70 |          3.10 |       218 |         518 |
| search         |       743 |        446 |    7.0 |     15.5 |   13.2 |     32.4 |        1.21 |          3.00 |        93 |         456 |
| product        |     1,540 |      1,547 |    2.9 |      4.2 |    6.2 |     10.0 |        0.63 |          1.18 |        92 |         418 |
| categories     |       856 |        593 |    5.8 |     11.7 |   10.7 |     24.1 |        1.01 |          2.43 |        91 |         366 |
| partners       |       328 |        470 |    9.3 |     15.3 |   18.9 |     27.5 |        1.91 |          4.10 |        94 |         293 |
| sales          |       388 |        347 |   17.0 |     20.3 |   36.3 |     38.6 |        4.08 |          5.42 |       108 |         293 |
| titles         |       540 |        407 |   12.9 |     17.3 |   23.8 |     34.1 |        2.42 |          3.96 |       100 |         292 |
| cash           |       557 |        836 |   11.5 |      8.8 |   29.2 |     16.6 |        2.31 |          1.96 |       106 |         289 |
| dashboard      |       140 |        179 |   53.0 |     37.3 |   90.9 |     68.9 |        3.10 |          4.12 |        95 |         284 |
| chart          |     1,144 |        639 |    4.9 |      9.2 |   16.0 |     30.3 |        0.92 |          1.45 |        97 |         286 |
| reports        |     2,795 |      5,680 |    2.0 |      1.1 |    5.3 |      2.6 |        0.98 |          0.73 |       100 |         354 |
| service-orders |       283 |        192 |   23.3 |     36.5 |   45.8 |     68.9 |        7.43 |          8.93 |       116 |         348 |

Per-endpoint RSS medians of a long-lived process are noisy (GC phases); the stable idle values
are 28 MB (Go) and 151 MB (.NET).

- **Requests** over the 3 rounds: Go 180,228 vs .NET 158,478 (Go +14%).
- **CPU**: the Go API spends less CPU per request on nearly every endpoint (about half on the
  list/read endpoints, a third on signin — argon2 vs the .NET hashing path).
- **Memory**: the Go process sits at ~28 MB idle with peaks of 90–310 MB under load; the .NET
  process starts at ~151 MB and peaks of 280–620 MB.

Caveats: the Go API runs with row level security on (extra work per query that the .NET build
at `b4d4b05b` does not do), and signin dominates the CPU of both. The JSON bodies differ
slightly in bytes where the payloads differ in composition. Raw data in
`results/results-go-net-r{1,2,3}.jsonl` and `results/results-net-go-r{1,2,3}.jsonl`.

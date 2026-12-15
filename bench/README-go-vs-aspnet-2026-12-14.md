# Benchmark: the Go API vs the ASP.NET Core API on .NET 11 (2026-12-14)

- **A, Go**: `api/` at `cf9286d6`, `go build ./cmd/decisao` (Go 1.27.5).
- **B, .NET**: `backend/` of the working tree after the port to parity with Go (483 routes),
  `dotnet publish -c Release` (.NET SDK 11.0.101).

One iMac (i7-9700KF, 8 cores, 32 GB, macOS), one PostgreSQL 18.7 in Docker (`max_connections=200`,
`shared_buffers=256MB`, data in tmpfs), a database per API, migrated by its own API. Each seeded
by its own `seed-demo` with 10 companies (`--seed 1`…`10 --password benchdemo1 --no-images`, the
first `--cnpj DEMO0731000108 --owner-email dono.bench@demo.decisao.net`): the same totals on both
(10 companies, 1,700 products, 2,000 sales orders, 400 service orders, 380 partners; 69 MB vs
67 MB), then `vacuum analyze`. Both freshly started with memory storage, mail mock, jobs off, the
same JWT keys, `LOG_LEVEL=warn`, `API_DOMAIN=localhost`. The load signs in as the owner of the
first company.

Method: `paired.sh`, 15 endpoints × 6 pairs of 3 s slices at 8 connections, the order flipped
every pair; `pairs paired.jsonl a/b` gives the median of the per-pair ratios Go/.NET (above 1:
Go faster). `load2` reads the CPU and the memory of a process on macOS from `ps`
(`load2/proc_other.go`).

Not the machine, the operating system or the PostgreSQL setup of `README-go-vs-aspnet-2026-11-18.md`
(a Windows laptop, native PostgreSQL): compare the ratios with that run, not the absolute numbers.
Here the database is behind the network of Docker Desktop, which adds the same cost per query to
both sides and so pulls the ratios of the database-bound endpoints towards 1.

## Results (A = Go, B = .NET)

| Endpoint | Go req/s | .NET req/s | Go/.NET | range | Go p50 ms | .NET p50 ms | Go/.NET CPU per request | Go peak MB | .NET peak MB |
|---|---:|---:|---:|---|---:|---:|---:|---:|---:|
| health | 7899 | 5715 | **1.39×** | 1.36–1.72 | 0.9 | 1.2 | 0.33× | 94 | 229 |
| signin | 107 | 91 | **1.17×** | 1.16–1.25 | 71.0 | 83.1 | 0.92× | 246 | 264 |
| openapi | 6648 | 10145 | **0.65×** | 0.62–0.67 | 0.1 | 0.1 | 0.34× | 297 | 353 |
| products | 4032 | 2139 | **1.88×** | 1.83–1.94 | 1.7 | 3.2 | 0.42× | 299 | 339 |
| search | 4893 | 2285 | **2.14×** | 2.08–2.17 | 1.5 | 3.1 | 0.29× | 299 | 339 |
| product | 7254 | 4720 | **1.53×** | 1.49–1.57 | 1.0 | 1.5 | 0.30× | 299 | 338 |
| categories | 6223 | 2739 | **2.27×** | 2.22–2.33 | 1.1 | 2.6 | 0.28× | 299 | 340 |
| partners | 2207 | 1888 | **1.17×** | 1.14–1.21 | 3.3 | 3.6 | 0.41× | 300 | 369 |
| sales | 1500 | 1135 | **1.33×** | 1.30–1.36 | 4.7 | 5.6 | 0.55× | 300 | 382 |
| titles | 2467 | 1681 | **1.46×** | 1.44–1.49 | 2.9 | 4.0 | 0.45× | 301 | 367 |
| cash | 2673 | 2139 | **1.25×** | 1.22–1.27 | 2.7 | 3.2 | 0.63× | 301 | 348 |
| dashboard | 2602 | 1275 | **2.03×** | 2.01–2.06 | 2.7 | 4.1 | 0.35× | 301 | 347 |
| chart | 5924 | 4543 | **1.30×** | 1.29–1.31 | 1.2 | 1.5 | 0.50× | 301 | 347 |
| reports | 37398 | 14013 | **2.67×** | 2.62–2.92 | 0.1 | 0.3 | 0.14× | 301 | 459 |
| service-orders | 820 | 570 | **1.44×** | 1.41–1.45 | 8.7 | 11.4 | 0.48× | 301 | 400 |

Geometric mean of the medians Go/.NET: **1.50×**. Responses other than 200: 0 (1,730,171
requests to Go, 1,023,794 to .NET). The CPU column is the CPU of the API process per request, Go
over .NET. Resident memory after the run: Go 309 MB, .NET 396 MB (Go's grows at `signin`, the
memory of Argon2id, and stays).

## Reading

- Go serves **1.50×** the requests of .NET and wins 14 of 15, at 0.14–0.63× the CPU per request
  (0.92× at `signin`, where both spend their time in Argon2id). In the run of 2026-11-18 the mean
  was 1.45× (on .NET 10, another machine).
- .NET wins `openapi` (0.65×), as before, though it uses three times the CPU per request there.
- `dashboard` went from 1.19× to 2.03×, and `signin` from 0.90× to 1.17×. Whether Go got faster
  or .NET slower on these two was not looked into; they are the first places to look for a
  regression in `backend/`.
- `partners`, `cash`, `chart` and `sales` are within 1.17–1.33×: mostly time in PostgreSQL.

Files: `results/go-vs-aspnet-2026-12-14/`.

## After tuning the .NET API (2026-12-15)

Three changes in `backend/`, measured the same way on the same machine:

- no `DISCARD`/`RESET` round trip when a connection goes back to the pool (`No Reset On Close`);
- `/v1/reports` serializes each entry of the catalog once;
- a list whose page comes back short does not run the count.

The new .NET build serves **1.17×** the requests of the build above (4 pairs, 15 endpoints:
`table-aspnet-before-vs-after.md`; `search` 1.84×, `categories` 1.76×, `reports` 1.50×, most
others 1.07–1.11×). Against it, Go now serves **1.23×** (3 pairs: `table-after-tuning.md`, where
A = .NET and B = Go), from 1.09× (`partners`) to 1.77× (`reports`); .NET still wins `openapi`.

- `dashboard` is 1.16× in this run. The changes moved it 1.02×, so most of the 2.03× above was
  not the code: each API seeds its own demo data, slightly different, and the handler already
  sends its statements in one round trip.
- PostgreSQL spends the same time for both APIs on the product list (0.37 ms per request); what
  is left of the gap is the work of .NET itself per request, spread over EF Core, JSON,
  compression and the middlewares, with no single hot spot in the CPU profile.
- At 8 connections the throughput is bound by the latency of a request, not by CPU. Turning the
  spinning of the thread pool off (`DOTNET_ThreadPool_UnfairSemaphoreSpinLimit=0`) left the
  throughput as it was (1.01×) and took about 15% of the CPU per request on most endpoints
  (more on `/health`, 1.19×). Not applied: it should be measured on the Linux server first.

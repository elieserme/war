# Benchmark: the Go API (discriminator) vs the ASP.NET Core API, Windows host

- **A, Go**: `api/` working tree after the move to tenant by discriminator (2026-11-14):
  fiber v3, pgx/v5, every company in `public` keyed by `tenant_id`, explicit filters, no RLS.
- **B, ASP.NET Core**: `backend/` at `7444fbd1` (FastEndpoints + EF Core/Npgsql, .NET 10,
  `dotnet publish -c Release`): also tenant by discriminator, by an EF query filter, no RLS.
  Argon2id on native libsodium, the sales chart grouped in SQL.

Both hash passwords with Argon2id m=19456 KiB, t=2, p=1 (Go: x/crypto; .NET: libsodium).

One Windows laptop, one PostgreSQL 18.6 (embedded-postgres binaries, `max_connections=200`),
a fresh database per API owned by its own role and migrated by its API. Each seeded through
its own `seed-demo` with 10 companies: `--cnpj DEMO0731000108 --seed 1 --owner-email
dono.bench@demo.decisao.net` and `--seed 2`…`10`, all `--password benchdemo1 --no-images`.
The totals per company match (150 products, 200 sales orders, 40 service orders, 30
customers…); the two seeds draw different random numbers, so smaller counts differ (Go 5
cancelled sales vs .NET 9, 14 vs 11 quotes, the status mix of the service orders) and the
CNPJs of seeds 2–10 differ. `vacuum analyze` on both, both APIs freshly started, memory
storage, mail mock, jobs off, the same JWT keys. The load signs in as the owner of the first
company.

Method as in `README-discriminator-vs-schema.md`: `paired.sh`, 15 endpoints × 6 pairs of
3 s slices at 8 connections, order flipped every pair; `pairs ... a/b` reports the median of
the per-pair ratios Go/.NET (above 1: Go faster, or uses more CPU per request).

## Results (A = Go, B = .NET)

| Endpoint | pairs | A req/s | B req/s | A/B req/s | range | A p50 ms | B p50 ms | A/B CPU per request | A peak RSS MB | B peak RSS MB |
|---|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|
| health | 6 | 11803 | 8041 | **1.52×** | 1.31–1.81 | 0.6 | 0.8 | 0.57× | 85 | 275 |
| signin | 6 | 67 | 78 | **0.86×** | 0.70–0.89 | 118.7 | 96.1 | 1.46× | 293 | 298 |
| openapi | 6 | 1947 | 3347 | **0.59×** | 0.54–0.62 | 2.2 | 1.8 | 1.30× | 108 | 240 |
| products | 6 | 2653 | 2177 | **1.23×** | 1.05–1.28 | 2.6 | 3.3 | 0.68× | 108 | 239 |
| search | 6 | 3212 | 1914 | **1.67×** | 1.38–1.73 | 2.1 | 3.8 | 0.42× | 107 | 234 |
| product | 6 | 8704 | 4911 | **1.75×** | 1.73–1.93 | 0.7 | 1.4 | 0.46× | 91 | 229 |
| categories | 6 | 5669 | 2702 | **1.92×** | 1.87–2.48 | 1.2 | 2.6 | 0.44× | 109 | 229 |
| partners | 6 | 2622 | 1552 | **1.65×** | 1.62–1.88 | 2.6 | 4.7 | 0.50× | 111 | 234 |
| sales | 6 | 1281 | 1081 | **1.20×** | 1.15–1.29 | 5.2 | 6.6 | 0.77× | 104 | 243 |
| titles | 6 | 1984 | 1610 | **1.27×** | 1.16–1.33 | 3.4 | 4.5 | 0.68× | 111 | 238 |
| cash | 6 | 2280 | 2424 | **0.98×** | 0.83–1.16 | 3.0 | 2.9 | 1.17× | 110 | 245 |
| dashboard | 6 | 842 | 555 | **1.48×** | 1.36–1.63 | 9.0 | 13.3 | 0.64× | 108 | 237 |
| chart | 6 | 5305 | 3560 | **1.46×** | 1.37–1.61 | 1.3 | 2.0 | 0.75× | 111 | 237 |
| reports | 6 | 5599 | 7683 | **0.72×** | 0.67–0.77 | 1.1 | 0.8 | 1.15× | 109 | 283 |
| service-orders | 6 | 677 | 612 | **1.13×** | 1.04–2.06 | 9.6 | 10.9 | 0.91× | 92 | 287 |

Geometric mean of the medians A/B: 1.23×. Responses other than 200: 0.

## Memory

| | Go | .NET |
|---|---:|---:|
| API working set, idle at start | 18.7 MB | 140 MB |
| API working set, after the run | 80 MB | 291 MB |
| API peak under load (typical endpoint) | 85–111 MB | 229–287 MB |
| PostgreSQL pool backends after the run | 8, 249 MB | 8, 205 MB |
| Database size (10 companies) | 68 MB | 61 MB |

## Reading

- **Go serves 1.23× the requests of .NET** (geometric mean over 15 endpoints) and wins 11 of
  15. The reads of lists and records are 1.2–1.9× faster at about half the CPU per request
  (`product` 1.75×, `categories` 1.92×, `search` 1.67×, `partners` 1.65×).
- **.NET wins three**: `openapi` (0.59×; not investigated why),
  `reports` (0.72×) and `signin` (0.86×: Go spends 1.46× the CPU per signin;
  the pure-Go Argon2id against native libsodium). `cash` is a tie.
- **Memory**: Go uses 2.5–3× less: ~110 MB vs ~240 MB under load, 19 vs 140 MB idle.
  The PostgreSQL backends cost about the same (EF Core's connections use slightly less).
- Since both now filter by `tenant_id` without RLS, this is a closer comparison than the
  earlier `README-go-vs-aspnet.md` (where Go carried RLS).

Files: `results/go-disc-vs-aspnet/`.

## Where .NET was faster, after three changes to the Go API

The three endpoints where .NET was faster, plus `cash` (a tie), measured again the same way
against the same .NET process:

1. **`openapi`**: the document is static, but Go gzipped all 328 KB of it at level 1 on every
   request: load2's Go client sends `Accept-Encoding: gzip`, and .NET does not compress at
   all. It is now gzipped once at start at the best level (`core.Precompressed`): 17.0 KB on
   the wire instead of 23.7 KB.
2. **`reports`** (the catalog, `GET /v1/reports`): it was built and gzipped on every request,
   though it only changes with the permissions of the caller. It is now built once per set of
   reports a caller may run (at most 1,024 kept) and gzipped once.
3. **`signin`**: x/crypto's Argon2id allocates its 19 MiB of blocks on every hash. In
   `internal/argon2`, a copy of x/crypto v0.58.0 (BSD), the block memory is reused, at most 4
   arrays per size (the hashing limit), and given back after 10 s with no hash. The first pass
   overwrites instead of XORing, so reused memory needs no zeroing; a test checks the output
   against x/crypto on dirty memory. Allocation per hash: 19.9 MB to 2.5 KB.

| Endpoint | pairs | A req/s | B req/s | A/B req/s | range | A p50 ms | B p50 ms | A/B CPU per request | A peak RSS MB | B peak RSS MB |
|---|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|
| openapi | 6 | 5607 | 3371 | **1.66×** | 1.53–2.04 | 0.5 | 1.8 | 0.11× | 88 | 240 |
| reports | 6 | 14064 | 8231 | **1.71×** | 1.65–1.72 | 0.6 | 0.8 | 0.21× | 90 | 291 |
| signin | 6 | 76 | 82 | **0.94×** | 0.83–1.14 | 104.8 | 92.8 | 1.31× | 200 | 302 |
| cash | 6 | 2616 | 2743 | **0.95×** | 0.84–0.97 | 2.7 | 2.6 | 1.17× | 169 | 236 |

Geometric mean of the medians A/B: 1.26×. Responses other than 200: 0.

- `openapi` 0.59× to **1.66×** and `reports` 0.72× to **1.71×**, at a tenth to a fifth of
  the CPU per request of .NET.
- `signin` 0.86× to **0.94×**, and its peak memory from 293 to 200 MB. The rest of the gap
  is the hash itself: libsodium's native Argon2id against Go's SSE assembly.
- `cash` stays about even (0.95×, range 0.84–0.97). Its queries take under a millisecond;
  its time is JSON and gzip of 11 KB, which .NET does not compress.
- A first version used a `sync.Pool` for the hash memory: signin peaked at 369 MB, because
  the pool keeps arrays through a GC cycle more. A bounded list without the idle release kept
  76 MB live and raised the heap target of the next requests (`cash` peaked at 296 MB).

Files: `results/go-disc-vs-aspnet/paired-go-opt-net.jsonl`, `table-opt.md`.

## Both compressing: the Go API at 54b87573/8ac2abc7, .NET with response compression

`backend/` now compresses (zstd, br, gzip at their fastest levels; the OpenAPI document
precompressed at the best level of each), so with load2's `Accept-Encoding: gzip` both APIs
now gzip every answer. Run again from scratch: fresh databases, both seeded the same way (10
companies, 200 sales orders each), `vacuum analyze`, both freshly started, the full 15
endpoints. CPU is the CPU of the API process per request; peak RSS the median of the peaks
of the slices.

| Endpoint | Go req/s | .NET req/s | Go/.NET | Go CPU ms/req | .NET CPU ms/req | Go peak MB | .NET peak MB |
|---|---:|---:|---:|---:|---:|---:|---:|
| health | 10178 | 4455 | **1.89×** | 0.234 | 0.707 | 99 | 258 |
| signin | 70 | 77 | **0.92×** | 61.1 | 45.6 | 248 | 252 |
| openapi | 5219 | 5782 | **0.93×** | 0.168 | 0.197 | 263 | 201 |
| products | 2912 | 1813 | **1.55×** | 1.076 | 1.946 | 134 | 224 |
| search | 3142 | 1649 | **1.97×** | 0.718 | 1.900 | 124 | 224 |
| product | 7331 | 3836 | **1.97×** | 0.330 | 0.876 | 109 | 228 |
| categories | 5082 | 2330 | **2.18×** | 0.582 | 1.461 | 128 | 231 |
| partners | 2516 | 1198 | **2.02×** | 1.247 | 3.007 | 127 | 233 |
| sales | 1388 | 1043 | **1.34×** | 2.765 | 3.947 | 130 | 258 |
| titles | 2230 | 1541 | **1.45×** | 1.494 | 2.563 | 131 | 257 |
| cash | 2295 | 1942 | **1.17×** | 1.513 | 1.501 | 130 | 241 |
| dashboard | 779 | 548 | **1.37×** | 1.393 | 2.210 | 124 | 237 |
| chart | 4907 | 2998 | **1.60×** | 0.631 | 0.883 | 131 | 234 |
| reports | 11482 | 4048 | **2.60×** | 0.143 | 0.904 | 120 | 277 |
| service-orders | 617 | 515 | **1.22×** | 5.209 | 7.280 | 140 | 280 |

Go/.NET is the median of the per-pair ratios (`table-compressed.md` has the ranges); the
geometric mean is **1.54×** (1.23× when only Go compressed). Responses other than 200: 0.

- With the gzip work now on both sides, Go wins 13 of 15, most of the reads by 1.5–2.2×
  at a third to a half of the CPU per request. `cash`, a loss before, is 1.17×.
- `openapi` 0.93×: both send a precompressed document; .NET's is smaller on the wire
  (14.2 KB, `SmallestSize` gzip, against Go's 17.0 KB) and costs about the same CPU.
- `signin` 0.92×: libsodium's Argon2id, as before.
- Go's peak on `openapi` (263 MB) is the hash memory `signin` just left: the endpoint
  after it in the run, inside the 10 s before the arrays are released.
- .NET answers `health` at about half its earlier rate (4455 against 8041 req/s), most
  likely because the compression middleware now gzips even its 40-byte body: it has no
  minimum size, where Go skips anything under 1 KB. Not profiled.

Files: `results/go-disc-vs-aspnet/paired-go-net-compressed.jsonl`, `table-compressed.md`.

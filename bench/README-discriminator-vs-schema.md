# Benchmark: tenant by discriminator vs tenant by schema, Windows host

The Go API (fiber v3) moved from one PostgreSQL schema per company to every company in
`public` keyed by `tenant_id`, with no row level security (2026-11-14). This compares the
two builds:

- **A, discriminator**: the working tree after the refactor. 46 company tables in `public`,
  primary and foreign keys led by `tenant_id`, every statement filtering by it explicitly.
- **B, schema**: `3808884a`, one schema per company (`t_<cnpj>`) chosen by `search_path`.

One machine (a Windows laptop), one PostgreSQL 18.6 run natively from the embedded-postgres
binaries (`max_connections=200`), a fresh database per API, each owned by its own role and
migrated by its API at start. Each was seeded with the same **10 demo companies**:
`seed-demo --cnpj DEMO0731000108 --seed 1 --owner-email dono.bench@demo.decisao.net` plus
`--seed 2`…`10`, all `--password benchdemo1 --no-images`. The CNPJs and counts are
identical on both sides (2,000 sales orders, 10 companies). `vacuum analyze` was run on both
before the load. Both APIs were native builds with memory storage, mail mock and the jobs
off. The load signs in as the owner of the first company.

Method: `paired.sh` with load2: for each of 15 endpoints, 6 pairs of 3 s slices at 8
connections, one slice of each build per pair, the order flipped every pair. `pairs ... a/b`
gives the median of the per-pair ratios A/B (above 1 means A is faster or uses more), so the
drift of the laptop's clock cancels. CPU is process time per 1,000 requests. RSS is the peak
working set of the API process in each slice (median over the slices).

## Results (A/B)

| Endpoint | pairs | A req/s | B req/s | A/B req/s | range | A p50 ms | B p50 ms | A/B CPU per request | A peak RSS MB | B peak RSS MB |
|---|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|
| health | 6 | 12419 | 12472 | **1.00×** | 0.99–1.15 | 0.6 | 0.6 | 0.94× | 85 | 84 |
| signin | 6 | 56 | 56 | **1.02×** | 0.98–1.07 | 139.8 | 139.9 | 0.99× | 311 | 285 |
| openapi | 6 | 1578 | 1573 | **1.02×** | 0.56–1.05 | 3.1 | 3.1 | 0.97× | 110 | 105 |
| products | 6 | 2128 | 2251 | **0.95×** | 0.86–1.00 | 3.2 | 3.0 | 1.05× | 106 | 106 |
| search | 6 | 2685 | 2834 | **0.94×** | 0.93–0.97 | 2.6 | 2.4 | 1.01× | 108 | 106 |
| product | 6 | 6924 | 7041 | **1.00×** | 0.95–1.03 | 1.1 | 1.1 | 1.02× | 90 | 89 |
| categories | 6 | 4299 | 4159 | **1.03×** | 0.97–1.21 | 1.6 | 1.6 | 0.99× | 107 | 108 |
| partners | 6 | 2045 | 2123 | **0.92×** | 0.73–1.17 | 3.1 | 3.1 | 0.99× | 107 | 109 |
| sales | 6 | 980 | 1059 | **0.92×** | 0.71–1.90 | 6.7 | 6.0 | 0.96× | 101 | 100 |
| titles | 6 | 1364 | 1451 | **0.91×** | 0.62–1.09 | 4.5 | 4.3 | 1.03× | 109 | 108 |
| cash | 6 | 2254 | 2087 | **0.98×** | 0.87–1.33 | 2.9 | 3.2 | 0.97× | 110 | 110 |
| dashboard | 6 | 718 | 529 | **1.27×** | 0.83–1.48 | 10.0 | 11.4 | 0.92× | 116 | 107 |
| chart | 6 | 3884 | 4362 | **0.93×** | 0.70–2.50 | 1.7 | 1.5 | 0.97× | 113 | 111 |
| reports | 6 | 3817 | 4107 | **1.03×** | 0.61–1.23 | 1.4 | 1.3 | 1.00× | 111 | 108 |
| service-orders | 6 | 592 | 757 | **0.87×** | 0.61–1.03 | 10.1 | 8.6 | 1.04× | 94 | 91 |

Geometric mean of the medians A/B: 0.98×. Responses other than 200: 0.

## PostgreSQL

| | A, discriminator | B, schema |
|---|---:|---:|
| Database size (10 companies) | 68 MB | 118 MB |
| Relations in `pg_class` | 741 | 2,818 |
| Pool backends after the run | 8 | 8 |
| Their working set | 244 MB (30 MB each) | 234 MB (29 MB each) |
| API idle working set at start | 18.7 MB | 18.5 MB |

## Reading

- **Throughput and CPU are a tie at 10 companies.** The geometric mean is 0.98×, and every
  per-endpoint range except `search` (0.93–0.97) and `products` (0.86–1.00) contains 1.0.
  CPU per request is within ±8% everywhere. The two slightly slower lists read shared tables
  that hold all 10 companies; their composite `(tenant_id, ...)` indexes keep it to about 5%.
  `dashboard` (1.27×) and `service-orders` (0.87×) have ranges too wide to call.
- **API memory is the same.** Both builds peak at 85–110 MB under load (signin, which runs
  bcrypt, peaks near 300 MB on both).
- **The database is smaller with the discriminator.** It has 4× fewer relations and 42% less
  disk. Schema-per-company adds about 280 relations per company: every table, index and
  sequence again. Backend memory was equal here because the load touched one company. With
  many companies served by the same connections, each backend's relation cache grows with
  every schema it visits under B, but not under A.
- **What this run does not cover.** At 10 companies, B's cost (the catalog, the relation
  cache, migrating every schema) and A's cost (larger shared tables and indexes) are both
  still small. Both grow with the number of companies, in different directions. This run
  measured neither at scale.

Files: `results/discriminator-vs-schema/` (raw slices, the client's stderr, the table).

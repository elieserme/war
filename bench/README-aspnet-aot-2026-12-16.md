# Benchmark: the ASP.NET Core API before and after the move to Native AOT (2026-12-16)

Three builds of `backend/`:

- **base**: `04491f0` (main before the work), EF Core, JIT (`dotnet publish -c Release`);
- **JIT**: `934f24a`, SQL over Npgsql without EF Core, published with `-p:PublishAot=false`;
- **AOT**: `934f24a`, the same code as a Native AOT binary (`-r linux-x64`), as the image ships it.

One cloud VM (Intel Xeon, 4 vCPUs, 15 GB, Linux), PostgreSQL 18.7 in Docker (`max_connections=200`,
`shared_buffers=256MB`, data in tmpfs). One database seeded by the AOT build's `seed-demo` (10
companies, `--seed 1`…`10 --password benchdemo1 --no-images`, the first `--cnpj DEMO0731000108
--owner-email dono.bench@demo.decisao.net`: 1,700 products, 2,000 sales orders, 400 service orders,
380 partners, 74 MB), `vacuum analyze`, then copied as the template of one database per build, so
all three read the same rows. Memory storage, mail mock, jobs off, the same JWT keys, `LOG_LEVEL=warn`.

Method: `paired.sh`, 15 endpoints × 6 pairs of 3 s slices at 8 connections. Two runs: base vs AOT,
then JIT vs AOT. The load generator, the APIs and PostgreSQL share the 4 vCPUs, so the absolute
numbers are low and the ratios are what to read.

## Results

The req/s columns come from the two runs (base and AOT from the first, JIT from the second). The
ratios are medians of pairs; JIT/base is derived as (AOT/base) ÷ (AOT/JIT).

| Endpoint | base req/s | JIT req/s | AOT req/s | JIT/base | AOT/base | AOT/JIT | base peak MB | JIT peak MB | AOT peak MB |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| health | 10811 | 11497 | 10593 | 1.08× | 0.99× | 0.92× | 266 | 189 | 168 |
| signin | 151 | 167 | 172 | 1.09× | 1.13× | 1.04× | 322 | 266 | 243 |
| openapi | 6626 | 6478 | 6626 | 0.99× | 0.99× | 1.00× | 379 | 212 | 169 |
| products | 3143 | 3782 | 3509 | 1.22× | 1.12× | 0.92× | 331 | 237 | 182 |
| search | 4795 | 6149 | 5670 | 1.34× | 1.19× | 0.89× | 326 | 245 | 178 |
| product | 6333 | 8792 | 8045 | 1.41× | 1.28× | 0.91× | 339 | 238 | 176 |
| categories | 6452 | 8354 | 7688 | 1.30× | 1.18× | 0.91× | 334 | 236 | 173 |
| partners | 2558 | 3029 | 2801 | 1.21× | 1.09× | 0.90× | 343 | 244 | 182 |
| sales | 1312 | 1786 | 1736 | 1.39× | 1.33× | 0.96× | 365 | 243 | 183 |
| titles | 1962 | 2738 | 2587 | 1.41× | 1.31× | 0.93× | 345 | 241 | 182 |
| cash | 3182 | 3924 | 3529 | 1.22× | 1.11× | 0.91× | 358 | 242 | 183 |
| dashboard | 1467 | 1504 | 1468 | 1.02× | 1.00× | 0.98× | 363 | 244 | 184 |
| chart | 7034 | 7078 | 6313 | 1.03× | 0.91× | 0.88× | 371 | 249 | 182 |
| reports | 16655 | 16489 | 15376 | 0.99× | 0.92× | 0.93× | 353 | 238 | 177 |
| service-orders | 757 | 1029 | 962 | 1.35× | 1.27× | 0.94× | 408 | 270 | 200 |

Geometric means: JIT/base **1.19×**, AOT/base **1.11×**, AOT/JIT **0.93×**. Responses other than
200: 0.

Start (3 starts of each, ms from the exec to the first 200 of `/health/ready`, then the first
`GET /v1/products` after the signin, then the RSS):

| | ready | first product list | RSS |
|---|---:|---:|---:|
| base | 2.5 s | 108 ms | 224–239 MB |
| JIT | 1.0 s | 101 ms | 150–196 MB |
| AOT | 0.21 s | 19 ms | 139–141 MB |

Image (compressed, what a deploy pulls): base 145 MB (`aspnet:11.0`), AOT 114 MB (`runtime-deps:11.0`).

## Reading

- **Most of the throughput gain comes from taking EF Core out, not from AOT.** On the same JIT,
  the SQL layer serves 1.19× the requests of EF Core. The gain is largest on the lists and
  documents with children: `sales`, `titles` and `product` are near 1.4×, and `service-orders` is
  1.35×. It is none on what never went through EF (`openapi`, `reports`, `chart`, `dashboard`).
- **AOT costs about 7% of the throughput in steady state** against the same code on the JIT, with
  9–20% more CPU per request (`table-jit-vs-aot.md`). The JIT has dynamic PGO and AOT does not.
  `OptimizationPreference=Speed` did not change it (0.92× on 7 endpoints,
  `table-jit-vs-aotspeed.md`), so it is not applied.
- **What AOT gives**:
  - a start in 0.2 s instead of 1 s, with no warm-up, so the first request is as fast as the
    rest (19 ms against about 100 ms);
  - 20–30% less peak memory than the JIT build, and about half that of the base;
  - an image 21% smaller.
  These count on a small ARM server and in a rolling deploy more than 7% at a load the API does
  not reach.
- Net against the base, the AOT image serves **1.11×** the requests, with about half the memory and
  a twelfth of the start time. If throughput ever matters more than memory and start, the same code
  can ship on the JIT (`-p:PublishAot=false` and the `aspnet` image) for the 1.19×.

Files: `results/aspnet-aot-2026-12-16/`.

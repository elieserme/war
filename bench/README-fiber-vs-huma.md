# Benchmark: the Go API on fiber vs on echo/huma with row level security, Windows host

The Go API was taken back to one PostgreSQL schema per company and then moved from echo v4
to fiber v3 (2026-11-13). This compares it with the build it replaced:

- **A, the old one**: `36f9d7f2`, echo v5 + huma v2, every company in `public` by `tenant_id`
  under row level security. Its database made as production has it (`internal/testdb` of
  that commit: the owner migrates, the API connects as `decisao_app`, which cannot bypass
  RLS, and `db/privileged.sql` marks the search functions leakproof).
- **B, the new one**: fiber v3.6.1 on fasthttp, one schema per company (`t_<cnpj>`), HTTP/1.1
  only, with the list optimizations of `b4e01397` brought back (pgtype scan targets made once
  per query, `core.Object` on two slices instead of a map, the status history of the service
  orders read for the whole page by a `Preloader`). It connects as an ordinary role that
  owns its database and migrates it at start.

One machine (a Windows laptop), one PostgreSQL 18.6 run natively from the embedded-postgres
binaries (UTF-8, C locale, fsync on, `max_connections=200`), a database per API, each seeded
with the same demo company (`seed-demo --password benchdemo1 --owner-email
dono.bench@demo.decisao.net --no-images`: the same CNPJ and the same counts on both). Both
APIs native (`go build ./cmd/decisao`), memory storage, mail mock, the jobs off, the same JWT
keys. `load2` with 8 clients; all responses 200.

These numbers are not comparable with the ones of `README-go-vs-aspnet.md`: that run had its
PostgreSQL in Docker Desktop.

## Why paired slices

The first two runs used the rounds of `run-final.sh` (four rounds of 15 endpoints × 10 s per
API, the order alternated): they disagreed with each other. The first had B at +13% of the
requests, the second at −16%, with A doubling on endpoints that nothing had changed (the
product read 4,644 → 8,971 req/s). A check of 5 s slices showed why: this laptop changes
speed faster than a round lasts — A answered `/health` at 15,876, 9,548 and 4,658 req/s in
three windows within half a minute, and its CPU per request tripled with them (the clock of
the CPU, not the API). A round of 2.5 minutes per API cannot resolve ±20% on such a machine.

`paired.sh` runs, per endpoint, 6 pairs of 3 s slices (one of each build, the order flipped
every pair) and `pairs/` takes for each endpoint the median of the ratios B/A of the pairs:
the two sides of a pair are seconds apart, so the drift cancels in the ratio. The absolute
req/s in the tables are medians too and move with the machine; read the ratios.

## The result

| Endpoint | pairs | A req/s | B req/s | B/A req/s | range | A p50 ms | B p50 ms | B/A CPU per request |
|---|---:|---:|---:|---:|---|---:|---:|---:|
| health | 6 | 9650 | 11237 | **1.06×** | 0.85–1.28 | 0.6 | 0.6 | 0.73× |
| signin | 6 | 53 | 50 | **0.93×** | 0.78–1.01 | 161.3 | 163.6 | 0.99× |
| openapi | 6 | 1202 | 2153 | **1.80×** | 1.75–1.83 | 3.6 | 2.1 | 0.51× |
| products | 6 | 2565 | 3006 | **1.14×** | 0.92–3.16 | 2.7 | 2.3 | 0.87× |
| search | 6 | 2983 | 3359 | **1.13×** | 1.02–1.45 | 2.3 | 2.0 | 0.89× |
| product | 6 | 5459 | 7781 | **1.17×** | 0.71–1.93 | 1.2 | 0.9 | 0.82× |
| categories | 6 | 3431 | 5085 | **1.51×** | 1.24–2.00 | 2.0 | 1.3 | 0.77× |
| partners | 6 | 2421 | 2598 | **1.06×** | 0.75–1.29 | 2.8 | 2.6 | 0.98× |
| sales | 6 | 1087 | 1217 | **1.03×** | 0.82–1.60 | 6.1 | 5.4 | 0.98× |
| titles | 6 | 1453 | 1735 | **1.27×** | 0.93–1.77 | 4.6 | 3.5 | 0.92× |
| cash | 6 | 1992 | 2326 | **1.15×** | 1.02–1.47 | 3.3 | 2.9 | 0.91× |
| dashboard | 6 | 426 | 786 | **1.96×** | 1.72–2.37 | 17.2 | 8.9 | 0.83× |
| chart | 6 | 4398 | 5098 | **1.16×** | 1.00–1.78 | 1.5 | 1.3 | 0.82× |
| reports | 6 | 4587 | 4738 | **1.00×** | 0.77–1.13 | 1.2 | 1.2 | 0.95× |
| service-orders | 6 | 631 | 673 | **1.08×** | 0.96–1.31 | 9.7 | 9.5 | 0.93× |

Geometric mean of the medians B/A: **1.20×**. B spends less CPU per request on every
endpoint (signin even: the argon2 of the password is all of it).

- **The HTTP layer**: health 1.06× at 0.73× the CPU, the product read 1.17× — fiber on
  fasthttp costs less per request than echo with huma's validation and serialization.
- **The aggregates**: the dashboard at 1.96×. It reads many rows of the company, and under
  RLS the policy is checked on each of them; in its own schema there is no policy. (Not
  confirmed with the plans.)
- **The lists**: even or ahead (partners 1.06×, sales 1.03×, service orders 1.08×) once the
  optimizations of `b4e01397` are back; without them they were behind (below).
- **openapi** is not like for like: A serves the document huma generates (500 KB), B the
  hand-written one (328 KB).
- RSS: B peaked lower on every endpoint in the rounds (products 416 → 73 MB); the idle sizes
  were alike (≈ 25 vs 19 MB working set right after the start).

## The list optimizations alone

The same paired method, A the fiber build before them (`5b035da9`) and B after, on the
same database:

| Endpoint | pairs | A req/s | B req/s | B/A req/s | range | A p50 ms | B p50 ms | B/A CPU per request |
|---|---:|---:|---:|---:|---|---:|---:|---:|
| products | 6 | 1728 | 2393 | **1.45×** | 1.08–1.89 | 3.7 | 2.7 | 0.60× |
| search | 6 | 3386 | 3726 | **1.08×** | 0.98–1.20 | 2.0 | 1.8 | 0.86× |
| product | 6 | 8443 | 8492 | **1.05×** | 0.89–1.10 | 0.7 | 0.7 | 0.86× |
| categories | 6 | 3632 | 3732 | **1.16×** | 0.86–1.43 | 1.8 | 1.8 | 0.90× |
| partners | 6 | 1567 | 1710 | **1.19×** | 0.75–1.48 | 4.3 | 3.9 | 0.69× |
| sales | 6 | 769 | 1045 | **1.29×** | 1.13–1.84 | 8.3 | 6.0 | 0.68× |
| titles | 6 | 1678 | 1931 | **1.16×** | 0.91–1.36 | 3.9 | 3.2 | 0.70× |
| cash | 6 | 1745 | 2382 | **1.14×** | 1.03–1.76 | 3.7 | 2.9 | 0.83× |
| service-orders | 6 | 394 | 681 | **1.71×** | 1.59–2.27 | 18.3 | 9.5 | 0.59× |

Geometric mean: **1.24×**, at 0.59–0.90× the CPU per request: the N+1 of the service orders
(1.71×) and the maps of the records (products 1.45×, sales 1.29×), as `b4e01397` measured
them when it was written.

## What the run found besides

On a connection that sends no request within `ReadTimeout`, fasthttp answers a 408 nobody
asked for (only on the first request of a connection; later it closes in silence), and
the error handler turned it into a 400. The Go client of `load2`, which opens spare
connections, logged it as an "unsolicited response". `server.Serve` now closes such a
connection without an answer, as net/http does, and an unknown 408 or 431 keeps its status.
The paired run had none.

## Reproducing

```
cd bench/load2 && go build -o load2 . && cd ..
A_URL=http://localhost:8080 A_PID=<pid> B_URL=http://localhost:8082 B_PID=<pid> \
  EMAIL=dono.bench@demo.decisao.net PASSWORD=benchdemo1 ./paired.sh out.jsonl
cd pairs && go run . ../out.jsonl
```

Raw data in `results/fiber-vs-huma/`: `paired-huma-vs-fiber.jsonl` and
`paired-fiber-before-vs-after.jsonl` (one line per slice, with its `side` and `pair`), and
`rounds-run1.jsonl` and `rounds-run2.jsonl` (the two round runs that disagreed, with their
`side` and `round`; run 1 was before the list optimizations).

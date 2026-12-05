# Benchmark: PostgreSQL row level security on the Go API (2026-12-05)

What turning RLS on would cost the API of today (fiber v3, every company in `public` by
`tenant_id`, explicit filters in every statement). Unlike `README.md` "The two Go builds"
(2026-11-11), which compared fiber without RLS against echo/huma with RLS, this one runs **the
same binary** on two copies of the same database, so the difference is RLS alone.

## Setup

- One Windows laptop, PostgreSQL 18.6 native (the embedded binaries of `internal/testpg`,
  `max_connections=200`), two databases seeded with the same demo company (`seed-demo
  --password benchdemo1 --owner-email dono.bench@demo.decisao.net --no-images`, CNPJ
  `DEMO0731000108`), both owned by the role the API connects with (`nosuperuser
  nobypassrls`): a superuser would skip the policies.
- **A**: `rls_off`, as today. **B**: `rls_on`, after `bench/rls-on.sql`: RLS enabled and forced
  on the 55 tables with `tenant_id`, the policy of the old Go API (`tenant_id =
  current_setting('app.tenant_id')`) plus "an empty `app.tenant_id` sees every row" for the
  global contexts of today's API (signin, platform, jobs), and the `LEAKPROOF` marks of the old
  `db/privileged.sql` (the searches stay on their trigram indexes). `bench/rls-off.sql` undoes it.
- B ran the API with `DATABASE_ROW_SECURITY`, an experiment that is not in the API:
  `results/rls/experiment.patch` (`git apply` it to rerun; it also has `cmd/rlsbench`, the
  PostgreSQL of the run). With it, a write transaction sets the company in its `BEGIN` (one round
  trip, as the old API did); a read sets `app.tenant_id` on its connection with `select
  set_config(...)` in a round trip of its own, either only when the connection's company
  changes (**cached**) or on every read (**always**).
- Jobs off, memory storage, mail mock. `paired.sh`, 8 pairs of 3 s slices per endpoint, 8
  clients, `pairs/` for the medians of the ratios B/A. Every response 200 on both, and the same
  sizes (checked before the runs). The isolation checked by hand: with another CNPJ in
  `app.tenant_id`, B sees 0 of the 170 products, A all of them.

## Results (B/A, requests per second; medians of 8 pairs)

| endpoint | cached | always | what it reads |
|---|---:|---:|---|
| health | 1.01× | 1.00× | no database |
| signin | 1.01× | 1.00× | argon2 dominates |
| openapi | 0.96× | 1.02× | no database |
| products | **0.84×** | **0.78×** | count + page + images and balances |
| search | 0.98× | 0.88× | trigram index (kept under RLS) |
| product | 0.97× | **0.77×** | one row and its children |
| categories | 0.96× | 0.82× | |
| partners | 1.06× | 0.95× | |
| sales | 1.26×¹ | 0.91× | |
| titles | **0.85×** | 0.83× | count + page |
| cash | 0.93× | 0.86× | |
| dashboard | 0.93× | 0.87× | aggregates |
| chart | 0.97× | 0.83× | |
| reports | 1.01× | 1.00× | uses the pool directly, never sets the company² |
| service-orders | 0.96× | 0.92× | |
| **geometric mean** | **0.98×** | **0.89×** | |

¹ Noise: its pairs ranged from 0.92× to 1.98×.
² `reports.go`, `platform.go` and billing query the pool directly: under RLS they would read with
whatever company the connection had last, a bug to fix before any real rollout.

The CPU per request of the table of `pairs/` counts only the API process: the cost of the
policies is in PostgreSQL, and shows only in the requests per second.

## Inside PostgreSQL

`results/rls/timing.sql` (3,000 runs of each statement, as the API role, `app.tenant_id` set):
the plans are the same with and without RLS (same indexes, same buffers); the policy is one more
filter on each row the index returns.

| statement | rows | no RLS | bench policy (with the empty case) | strict policy |
|---|---:|---:|---:|---:|
| `count(*)` of the products | 170 | 25 µs | 46–56 µs | 35 µs |
| `count(*)` of the financial titles | 253 | 37 µs | 74–80 µs | 60 µs |
| `count(*)` of the stock movements | 805 | 55 µs | 190 µs | 100 µs |

About **0.15 µs per row read** with the bench policy, **0.06 µs per row** with the strict one
(`tenant_id = current_setting('app.tenant_id')` alone): the `OR` of the empty company more
than doubles it.

## Reading it

- **Per request, the cost is the round trip, not the policy.** Setting the company on every
  read (always) took 11% of the throughput, up to 23% on the small reads; when the connection
  already had it (cached), 2%. The old API avoided the round trip by sending the `set_config`
  in the same pipeline as the first statement (`git show 3ef5b932^:api/internal/core/db.go`,
  `pathConn`): with many companies sharing the pool, that design should land near the cached
  column, not the always one.
- **The policy itself is a per-row cost**, so it grows with the rows a statement reads, not
  with the requests: the lists with a `count(*)` (products, titles) lost 15% even in cached
  mode. A strict policy cuts it to about 40% of the bench one; that needs the global contexts
  (signin, platform, jobs) to stop reading company tables without a company, or to use a role
  with `BYPASSRLS` on a second pool.
- **One company only**: every row matched the policy. With many companies the explicit
  `tenant_id` filter still picks the rows by index before the policy runs, so the per-row cost
  should stay per row of the company, but this run does not prove it.
- Expected for production, with the strict policy and the pipelined `set_config`: about **2–5%
  fewer requests per second** on the API, more on the lists that count many rows.

## The implementation (2026-12-05)

RLS went into the API the cheapest way the numbers above point to (02 §6.1, DECISIONS.md):
the **strict policy** (`tenant_id = current_setting('app.tenant_id', true)`) for the role
`decisao_tenant`; the global contexts as the owner of the tables, which is not under it (no
`force`), instead of the empty-company case of the experiment; the role and the company
changed **in the pipeline of the first statement** of a read, and only when the connection
changes company (`internal/core/session.go`), and in the `BEGIN` of a write; the `LEAKPROOF`
of the searches (`db/privileged.sql`). The experiment's `DATABASE_ROW_SECURITY` and the
`bench/rls-*.sql` policy are not it.

Measured as above: the API of before on a database without RLS (A) against the new one on a
database made by it (`db/privileged.sql`, then `seed-demo`: the policies and grants of
`db/security.sql`), 8 pairs per endpoint (`results/rls/implemented.jsonl`):

| endpoint | B/A | | endpoint | B/A |
|---|---:|---|---|---:|
| health | 1.00× | | partners | 1.00× |
| signin | 1.00× | | sales | 1.00× |
| openapi | 1.00× | | titles | 1.01× |
| products | 0.89× | | cash | 0.97× |
| search | 0.96× | | dashboard | 0.97×¹ |
| product | 0.98× | | chart | 0.98× |
| categories | 0.97× | | reports | 1.01× |
| | | | service-orders | 0.98× |

**Geometric mean 0.98×: about 2% fewer requests per second**, the products list the most (it
counts every product of the company: 0.89×, and 0.96× in the rerun). The single reads that lost
23% to a round trip of their own in the "always" experiment lose 2–3%.

¹ The first run had the dashboard at 1.93×, in every pair: the two databases, seeded minutes
apart, had different statistics, and the one without RLS planned it worse. After `analyze` on
both, a rerun of three endpoints (`results/rls/implemented-analyzed.jsonl`): dashboard 0.97×,
products 0.96×, titles 0.98×.

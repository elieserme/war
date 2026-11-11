# bench

The load harness of the comparison between the APIs (the Go one, `api/`, and the Rust one,
`core/`): a small tool that hits the endpoints of one API and measures the requests per
second, the latency and the CPU and the memory of its process.

## The tool

`load2/` is a Go program (no dependencies outside the standard library):

```
cd bench/load2 && mise exec -- go build -o load2 .
```

It signs in once (`-email`, `-password`), then hits every endpoint of `-endpoints` for
`-time` with `-c` clients, and writes one JSON line per endpoint with the requests per
second, the percentiles, the CPU seconds per 1000 requests and the RSS of the process
(`-pid`).

## Running a comparison

`run-final.sh` runs the four APIs of the comparison (the Go with fiber v3 and no row level
security, the Rust without it, and the two older builds) in alternating rounds, so the
machine drifts the same for everyone:

```
./run-final.sh
```

The endpoints are the ones of the everyday use: `health`, `signin`, `openapi`, `products`,
`search`, `product`, `categories`, `partners`, `sales`, `titles`, `cash`, `dashboard`,
`chart`, `reports`, `service-orders`.

The `results/` directory has the rounds of the comparison of the PRs #20 (Go) and #21
(Rust): the medians of the rounds are the numbers in their descriptions.

## The two Go builds, with and without row level security

`run-rls.sh` compares the Go build with fiber v3 and no row level security against the Go
build with echo (huma) and the row level security of the database. The two need different
databases: the old one sets `app.tenant_id` per connection and lets the policy filter (and
takes the `tenant_id` of the inserts from the default of the column), the new one filters by
`tenant_id` itself and names the column. So the state of the database is switched between
the rounds (`bench/rls-on.sql` and `bench/rls-off.sql`), with the same data for the two.

Eight rounds of each (the first four with background load on the machine, the last four
quiet), medians of the rounds, requests per second:

| endpoint | Go (fiber, sem RLS) | Go (echo, com RLS) | fibra/echo |
|---|---|---|---|
| health | 12 163 | 11 020 | 1,10× |
| openapi | 2 154 | 1 191 | 1,81× |
| products | 2 622 | 2 455 | 1,07× |
| search | 3 557 | 3 361 | 1,06× |
| product | 7 591 | 8 631 | 0,88× |
| categories | 4 585 | 4 140 | 1,11× |
| partners | 2 349 | 2 241 | 1,05× |
| sales | 1 244 | 1 187 | 1,05× |
| titles | 1 809 | 1 656 | 1,09× |
| cash | 2 350 | 2 198 | 1,07× |
| dashboard | 934 | 605 | 1,54× |
| chart | 5 394 | 5 055 | 1,07× |
| reports | 6 047 | 6 188 | 0,98× |
| service-orders | 702 | 681 | 1,03× |
| signin | 16 | 17 | 0,98× (argon2) |
| **total** | **53 516** | **50 624** | **1,06×** |

CPU por requisição: 0,743 ms (fiber, sem RLS) e 0,833 ms (echo, com RLS). RSS no pico: 301 MB
e 303 MB. p50: 2,69 ms e 2,89 ms; p95: 4,16 ms e 4,39 ms.

Ou seja: **6% mais requisições por segundo e 11% menos CPU por requisição** com o fiber v3
e sem a row level security, com o openapi (+81%) e o dashboard (+54%) bem à frente e a
busca de um produto (−12%) atrás.

## A warning about the signin

The Rust API answers 415 when the body of a request has no `Content-Type` (the Go one does
not ask for it). A harness that forgets the header measures a fast error instead of the
argon2 of the password: the tool sends it for every request with a body.

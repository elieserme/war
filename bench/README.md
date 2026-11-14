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

## Paired slices, for a machine that drifts

On a laptop the clock of the CPU moves faster than a round lasts, and rounds of minutes per
API cannot resolve ±20%. `paired.sh` compares two builds in pairs of short slices (one of
each, the order flipped every pair) and `pairs/` takes the median of the ratios of the pairs,
where the drift cancels. `README-fiber-vs-huma.md` is the comparison it was made for.

## A warning about the signin

The Rust API answers 415 when the body of a request has no `Content-Type` (the Go one does
not ask for it). A harness that forgets the header measures a fast error instead of the
argon2 of the password: the tool sends it for every request with a body.

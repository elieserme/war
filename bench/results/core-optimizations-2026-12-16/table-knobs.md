| Endpoint | pairs | A req/s | B req/s | B/A req/s | range | A p50 ms | B p50 ms | B/A CPU per request | A peak RSS MB | B peak RSS MB |
|---|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|
| health | 4 | 6601 | 6277 | **0.93×** | 0.92–0.98 | 1.0 | 1.1 | 0.99× | 110 | 123 |
| product | 4 | 4798 | 4379 | **0.91×** | 0.87–0.95 | 1.4 | 1.6 | 1.02× | 109 | 104 |
| reports | 4 | 6622 | 6311 | **0.96×** | 0.91–0.98 | 0.9 | 1.0 | 0.94× | 111 | 106 |
| products | 4 | 2824 | 2751 | **0.97×** | 0.96–1.00 | 2.4 | 2.5 | 0.99× | 120 | 133 |
| dashboard | 4 | 1026 | 1015 | **0.98×** | 0.94–1.02 | 6.9 | 7.0 | 0.99× | 113 | 107 |

Geometric mean of the medians B/A: 0.95×. Responses other than 200: 0.

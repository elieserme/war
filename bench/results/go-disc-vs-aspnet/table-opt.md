| Endpoint | pairs | A req/s | B req/s | A/B req/s | range | A p50 ms | B p50 ms | A/B CPU per request | A peak RSS MB | B peak RSS MB |
|---|---:|---:|---:|---:|---|---:|---:|---:|---:|---:|
| openapi | 6 | 5607 | 3371 | **1.66×** | 1.53–2.04 | 0.5 | 1.8 | 0.11× | 88 | 240 |
| reports | 6 | 14064 | 8231 | **1.71×** | 1.65–1.72 | 0.6 | 0.8 | 0.21× | 90 | 291 |
| signin | 6 | 76 | 82 | **0.94×** | 0.83–1.14 | 104.8 | 92.8 | 1.31× | 200 | 302 |
| cash | 6 | 2616 | 2743 | **0.95×** | 0.84–0.97 | 2.7 | 2.6 | 1.17× | 169 | 236 |

Geometric mean of the medians A/B: 1.26×. Responses other than 200: 0.

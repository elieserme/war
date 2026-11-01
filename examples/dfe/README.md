# dfe-api

REST service for issuing, consulting and cancelling Brazilian electronic fiscal
documents, written in Object Pascal with [Free Pascal](https://www.freepascal.org/)
and the [Horse](https://github.com/HashLoad/horse) web framework.

- **NF-e** (goods, model 55/65) from the signed XML.
- **NFS-e** (services) from a JSON representation of the RPS.
- Pluggable backend: deterministic `mock` for development/CI and `acbr` for
  real `ACBrNFe` / `ACBrNFSe` integration.
- SQLite persistence, API-key authentication, idempotent issue requests,
  structured JSON errors, an OpenAPI 3 contract and built-in Swagger UI.

The default backend is `mock`: no certificate, no SEFAZ/prefecture access, and
every response is clearly labelled as simulated. Switching to `acbr` requires
building against the ACBr sources.

---

## Architecture

```
                 HTTP (Horse)
  client ─────────────────────────► DFe.Http
                                     │  request id, CORS, API key, errors
                                     ▼
                                  DFe.Services
                     validation │ idempotency │ orchestration
                          │            │             │
                          ▼            ▼             ▼
                    DFe.Storage   INFeGateway    INFSeGateway
                     (SQLite)          │             │
                                       ▼             ▼
                              mock  or  ACBrNFe / ACBrNFSe
```

The HTTP layer only translates requests and exceptions. Validation, idempotency
and persistence live in `DFe.Services`; the fiscal libraries are isolated behind
`INFeGateway` / `INFSeGateway` (`DFe.Gateway.pas`). The `acbr` implementations
are compiled only with `-dUSE_ACBR`.

A single process is a single issuer. ACBr calls are serialized per component,
and SQLite access is serialized with a critical section.

---

## Quick start (mock backend)

Requirements: Free Pascal 3.2.2+, the SQLite 3 runtime (`libsqlite3.so` or
`libsqlite3.so.0`) and `curl` for the examples. Horse is vendored under
`vendor/horse`.

```bash
git clone <this-repo> dfe && cd dfe
cp .env.example .env
# edit .env and set at least DFE_API_KEYS
make build
make run
```

Or with Docker:

```bash
cp .env.example .env
# set DFE_API_KEYS in .env
docker compose up -d --build
```

The service listens on `http://localhost:8080` (or `DFE_PORT`).

```bash
curl -s http://localhost:8080/health
curl -s http://localhost:8080/v1/nfe/status -H "X-Api-Key: $DFE_API_KEYS"
```

The OpenAPI document is served at `/openapi.yaml`, Swagger UI is at `/docs`,
and the Markdown reference is [`docs/API.md`](docs/API.md). The contract itself
lives in [`docs/openapi.yaml`](docs/openapi.yaml).

---

## Configuration

Configuration comes from environment variables. A `.env` file in the working
directory is loaded first (set `DFE_ENV_FILE` to use another path); real
environment variables always win. See [`.env.example`](.env.example) for the
full annotated list.

| Variable | Default | Purpose |
| --- | --- | --- |
| `DFE_API_KEYS` | — (required) | Comma-separated accepted keys. The service refuses to start when empty. |
| `DFE_HOST` / `DFE_PORT` | `0.0.0.0` / `8080` | Listen address. |
| `DFE_BACKEND` | `mock` | `mock` or `acbr`. |
| `DFE_DATA_DIR` | `./data` | Directory for the SQLite database. |
| `DFE_DB_PATH` | `<data>/dfe.db` | Explicit database file path. |
| `DFE_LOG_LEVEL` | `info` | `debug`, `info`, `warn` or `error`. |
| `DFE_CORS_ORIGINS` | `*` | `*` or a comma-separated origin list. |
| `DFE_MAX_BODY_BYTES` | `4194304` | Request body limit. |
| `DFE_OPENAPI_FILE` | `docs/openapi.yaml` | Override the file served at `/openapi.yaml`. |
| `DFE_SWAGGER_DIR` | `vendor/swagger-ui` | Directory with the Swagger UI assets. |
| `DFE_NFE_UF` | `SP` | SEFAZ state. |
| `DFE_NFE_AMBIENTE` | `homologacao` | `homologacao` or `producao`. |
| `DFE_NFE_MODEL` | `55` | `55` (NF-e) or `65` (NFC-e). |
| `DFE_NFE_SINCRONO` | `true` | Synchronous authorization. |
| `DFE_NFSE_CITY_CODE` | `3550308` | IBGE city code used when the payload omits it. |
| `DFE_NFSE_AMBIENTE` | `homologacao` | NFS-e environment. |
| `DFE_EMITTER_CNPJ` | — | Issuer CNPJ; when set, NF-e from another issuer gets `403`. |
| `DFE_EMITTER_IM` / `DFE_EMITTER_NAME` | — | Default NFS-e provider data. |
| `DFE_CERT_PFX` / `DFE_CERT_PASSWORD` | — | A1 certificate (required by `acbr`). |
| `DFE_SCHEMAS_PATH` | — | Official XML schema directory (PL_009_V4 etc.). |
| `DFE_NFSE_INI_CIDADES` / `DFE_NFSE_INI_PROVEDOR` | data dir | ACBr NFS-e INI directories. |
| `DFE_TIMEOUT_MS` / `DFE_RETRIES` | `30000` / `2` | Web service timeout and retries. |

---

## API

Every `/v1` request needs `X-Api-Key: <key>` or `Authorization: Bearer <key>`.
`/`, `/health`, `/openapi.yaml`, `/docs` and the Swagger UI assets are public.
The complete endpoint reference is in [`docs/API.md`](docs/API.md). Errors
always use:

```json
{
  "error": {
    "code": "document_rejected",
    "message": "The document was rejected by the authority",
    "request_id": "…",
    "details": { "chave": "…", "cstat": 539, "xmotivo": "…" }
  }
}
```

### Issue an NF-e

```bash
curl -s -X POST http://localhost:8080/v1/nfe \
  -H "X-Api-Key: $DFE_API_KEYS" \
  -H 'Content-Type: application/xml' \
  -H 'Idempotency-Key: order-2026-0001' \
  --data-binary @examples/nfe.xml
```

The access key is read from `infNFe/@Id`. A successful issue returns `201` with
the protocol, `cStat` and `status: "authorized"`. Repeating the request with the
same `Idempotency-Key` and body returns `200` and `replayed: true`; reusing the
key with a different body returns `409 idempotency_conflict`.

| Method | Path | Description |
| --- | --- | --- |
| `POST` | `/v1/nfe` | Issue from XML. |
| `POST` | `/v1/nfe/sign` | Sign XML (available with `acbr`; mock returns `501`). |
| `GET` | `/v1/nfe/status` | SEFAZ service status. |
| `GET` | `/v1/nfe/{chave}` | Stored document. |
| `GET` | `/v1/nfe/{chave}/xml?version=sent\|authorized` | XML. |
| `GET` | `/v1/nfe/{chave}/events` | Issue/cancel event trail. |
| `POST` | `/v1/nfe/{chave}/cancel` | Cancel with a ≥ 15-character justification. |

```bash
curl -s -X POST http://localhost:8080/v1/nfe/$CHAVE/cancel \
  -H "X-Api-Key: $DFE_API_KEYS" -H 'Content-Type: application/json' \
  -d '{"justificativa":"Erro de digitacao no pedido"}'
```

Cancellation keeps the authorized XML under `version=authorized` and appends the
cancellation event to the event trail.

### Issue an NFS-e

```bash
curl -s -X POST http://localhost:8080/v1/nfse \
  -H "X-Api-Key: $DFE_API_KEYS" \
  -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: service-2026-0001' \
  --data-binary @examples/nfse.json
```

The RPS `numero` is the resource id. `prestador` defaults to
`DFE_EMITTER_CNPJ` / `DFE_EMITTER_IM` / `DFE_EMITTER_NAME` when omitted;
`servico.codigoMunicipio` defaults to `DFE_NFSE_CITY_CODE`.

| Method | Path | Description |
| --- | --- | --- |
| `POST` | `/v1/nfse` | Issue from JSON. |
| `GET` | `/v1/nfse/{numero}` | Stored document. |
| `GET` | `/v1/nfse/{numero}/xml` | NFS-e XML. |
| `GET` | `/v1/nfse/{numero}/events` | Event trail. |
| `POST` | `/v1/nfse/{numero}/cancel` | Cancel with `motivo` (and optional `codigo`). |

### Documents and metrics

```bash
curl -s "http://localhost:8080/v1/documents?kind=nfe&status=cancelled&limit=20" \
  -H "X-Api-Key: $DFE_API_KEYS"

curl -s http://localhost:8080/v1/stats -H "X-Api-Key: $DFE_API_KEYS"
```

`GET /v1/documents` returns `{data, limit, offset, count}` ordered newest first.
`GET /v1/stats` returns overall totals, totals by kind/status and a per-kind
breakdown:

```json
{
  "total": 3,
  "byKind": { "nfe": 2, "nfse": 1 },
  "byStatus": { "processing": 0, "authorized": 0, "rejected": 1, "cancelled": 2, "error": 0 },
  "nfe": { "total": 2, "processing": 0, "authorized": 0, "rejected": 1, "cancelled": 1, "error": 0 },
  "nfse": { "total": 1, "processing": 0, "authorized": 0, "rejected": 0, "cancelled": 1, "error": 0 }
}
```

### Status model

`processing → authorized → cancelled`, or `processing → rejected`, or
`processing → error` when the gateway raises. Only `authorized` documents can be
cancelled; cancelling an already cancelled document replays the stored result.

A document left in `error` (or in `processing` by a previous process) is retried
instead of replayed when the same access key or `Idempotency-Key` is sent again.
The existing row and its event trail are reused, so retries never duplicate the
document. Operations that issue or cancel are serialized inside the process.

---

## Mock backend

The mock simulates the tax authority deterministically and records every
operation in SQLite:

- Any valid NF-e XML is authorized with `cStat 100`.
- An XML containing the marker `MOCK-REJECT` is rejected with `cStat 539`
  (`examples/nfe-reject.xml`).
- An XML containing the marker `MOCK-ERROR` raises a simulated transport error,
  stored as `status: "error"` with an `issue_error` event
  (`examples/nfe-error.xml`).
- NFS-e is authorized with `cStat 100` and a verification code derived from a
  UUID.
- Protocol numbers use the current timestamp.
- `POST /v1/nfe/sign` returns `501` because there is no certificate.

Do not use the mock for real fiscal documents.

---

## ACBr backend

The adapter units are `DFe.Gateway.ACBrNFe.pas` and
`DFe.Gateway.ACBrNFSe.pas`. They are excluded from normal builds and require
`-dUSE_ACBR` plus the ACBr sources and compiled packages.

Build outline:

```bash
# inside a Lazarus/FPC installation with ACBr packages compiled
fpc -Mdelphi -O2 -Sh -dUSE_ACBR \
  -Fuapi/src -Fuvendor/horse/src \
  -Fu$ACBR/Fontes -Fu$ACBR/Fontes/ACBrDFe ... \
  -FUapi/lib -FEapi/bin api/dfeapi.lpr
```

`make acbr ACBR_DIR=/path/to/ACBr` is provided as a starting point. ACBr's unit
layout changes between releases; the most reliable build is to open
`api/dfeapi.lpi` in Lazarus with the ACBr packages installed and add
`USE_ACBR` to the build mode. The mock build and its tests do not compile the
adapter units.

Required for the `acbr` backend:

- A valid A1 PKCS#12 certificate (`DFE_CERT_PFX`, `DFE_CERT_PASSWORD`).
- `DFE_EMITTER_CNPJ`, `DFE_EMITTER_IM`, `DFE_EMITTER_NAME`.
- The official XML schemas (`DFE_SCHEMAS_PATH`) and OpenSSL runtime.
- For NFS-e, the provider/city INI files pointed to by `DFE_NFSE_INI_CIDADES`
  and `DFE_NFSE_INI_PROVEDOR`, plus the city's NFS-e web service configuration.

NF-e calls are synchronous by default (`DFE_NFE_SINCRONO=true`). Set it to
`false` to send a lot and rely on the returned receipt; polling of receipts is
not implemented by the HTTP layer in this version.

---

## Persistence

SQLite database at `DFE_DB_PATH` with two tables:

- `documents` — one row per fiscal document, including sent/authorized XML,
  status, protocol, verification code, idempotency key and payload hash.
- `events` — issue, cancellation, rejection and error events.

The canonical schema is in [`db/schema.sql`](db/schema.sql). The service applies
WAL, `synchronous=NORMAL`, foreign keys and a 5 s busy timeout at startup.

Back up the database (and its `-wal`/`-shm` siblings) before upgrades. A single
process owns the file; do not point two instances at the same database.

---

## Tests

```bash
make test
```

`tests/smoke.sh` starts an isolated server on a random port with a temporary
database and exercises health, authentication, NF-e issue/replay/reject/cancel,
NFS-e issue/validation/cancel, document filters, stats, JSON 404 and 405.
Requires `bash`, `curl` and `python3`.

To test another binary or port:

```bash
BIN=api/bin/dfeapi PORT=18080 ./tests/smoke.sh
```

---

## Docker

```bash
docker build -t dfe-api:1.0.0 .
docker run --rm -p 8080:8080 \
  -e DFE_API_KEYS="$(openssl rand -hex 32)" \
  -v dfe-data:/app/data \
  dfe-api:1.0.0
```

The image contains the mock build only. Building the ACBr variant requires the
ACBr sources, a certificate and a larger base image; keep that in a separate
pipeline.

`docker-compose.yml` reads `.env`, exposes `${DFE_PORT:-8080}` and stores the
database in the `dfe-data` volume.

---

## Production checklist

- Set long random `DFE_API_KEYS`; rotate them by restarting with a new list.
- Terminate TLS in front of the service (reverse proxy or load balancer).
- Pin `DFE_CORS_ORIGINS` to known origins instead of `*`.
- Run one instance per database file; back up the SQLite file regularly.
- Use `DFE_BACKEND=acbr`, a valid certificate and `DFE_NFE_AMBIENTE=producao`
  only after homologation tests.
- Keep `DFE_LOG_LEVEL=info` in production; logs are single-line JSON.
- Monitor `/health` and the `error` counters in `/v1/stats`.

---

## Project layout

```
api/
  dfeapi.lpr              program entry point
  src/
    DFe.Types.pas         domain types, errors, JSON/XML/CNPJ/NF-e key helpers
    DFe.Config.pas        environment and .env configuration
    DFe.Log.pas           JSON line logger with request id
    DFe.Storage.pas       SQLite schema, CRUD, events, stats
    DFe.Gateway.pas       gateway interfaces and mock implementations
    DFe.Gateway.Factory.pas
    DFe.Gateway.ACBrNFe.pas
    DFe.Gateway.ACBrNFSe.pas
    DFe.Services.pas      validation, idempotency, orchestration
    DFe.Http.pas          middleware, routes and controllers
    DFe.Swagger.pas       Swagger UI page and vendored asset serving
docs/API.md               Markdown API reference
docs/openapi.yaml         OpenAPI 3.0 contract
examples/                 NF-e XML, rejection fixture, NFS-e JSON
db/schema.sql
tests/smoke.sh
vendor/horse/             Horse 3.2.0 sources
vendor/swagger-ui/        pinned swagger-ui-dist assets (Apache-2.0)
```

---

## Limitations

- One issuer per process; multi-company routing is not implemented.
- Only synchronous NF-e authorization is exposed; receipt polling for
  asynchronous lots is left to a future worker.
- NFS-e is modeled on the ABRASF/RPS fields used by ACBr; municipal
  particularities may require adapter changes.
- The ACBr adapter targets the APIs present in recent ACBr releases (NF-e 4.00
  and the ABRASF NFS-e providers) and is not exercised by the mock test suite.
- No XML schema validation is performed by the API itself before calling the
  backend; the backend/authority remains the source of truth.

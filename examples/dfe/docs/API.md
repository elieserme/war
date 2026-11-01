# dfe-api — HTTP API reference

REST service for issuing, consulting, retrying and cancelling Brazilian
electronic fiscal documents:

| Kind | Document | Backend components |
| ---- | -------- | ------------------ |
| NF-e | Goods invoice (model 55 or 65) | `ACBrNFe` |
| NFS-e | Service invoice (RPS → NFS-e) | `ACBrNFSe` |

The service is written in Object Pascal (Free Pascal / Lazarus) on top of the
[Horse](https://github.com/HashLoad/horse) web framework. Every operation is
persisted in SQLite, keyed by the NF-e access key or the NFS-e/RPS number, so
consultation, retries and auditing survive process restarts.

- **Interactive documentation:** [`/docs`](#openapi-and-swagger) (Swagger UI)
- **Machine-readable contract:** [`/openapi.yaml`](#openapi-and-swagger)
- **Configuration reference:** [`README.md`](../README.md#configuration)

## Table of contents

1. [Quick start](#quick-start)
2. [Conventions](#conventions)
3. [Authentication](#authentication)
4. [Common headers](#common-headers)
5. [Errors](#errors)
6. [Resource model](#resource-model)
7. [Endpoint summary](#endpoint-summary)
8. [System endpoints](#system-endpoints)
9. [NF-e endpoints](#nf-e-endpoints)
10. [NFS-e endpoints](#nfs-e-endpoints)
11. [Query and statistics endpoints](#query-and-statistics-endpoints)
12. [NFS-e request body](#nfs-e-request-body)
13. [Idempotency and retries](#idempotency-and-retries)
14. [Document lifecycle](#document-lifecycle)
15. [Mock backend](#mock-backend)
16. [Limits, timeouts and concurrency](#limits-timeouts-and-concurrency)
17. [OpenAPI and Swagger](#openapi-and-swagger)
18. [Troubleshooting](#troubleshooting)

## Quick start

```bash
# 1. Run the service (mock backend, no certificate needed)
DFE_API_KEYS=dev-key-123 DFE_PORT=8080 ./api/bin/dfeapi

# 2. Check it is alive
curl -s http://localhost:8080/health | jq

# 3. Issue the sample NF-e
curl -s -X POST http://localhost:8080/v1/nfe \
  -H 'X-Api-Key: dev-key-123' \
  -H 'Content-Type: application/xml' \
  -H 'Idempotency-Key: demo-nfe-1' \
  --data-binary @examples/nfe.xml | jq
```

Open <http://localhost:8080/docs> to try the same calls from Swagger UI.

## Conventions

| Item | Value |
| ---- | ----- |
| Base URL | `http://localhost:8080` by default (`DFE_HOST`, `DFE_PORT`) |
| API version | `1.0.0` (also returned by `GET /` and `GET /health`) |
| Route prefix | `/v1` for fiscal operations |
| Request body | NF-e: raw XML · NFS-e: JSON (`application/json`) |
| Response body | JSON, except XML document downloads |
| Timestamps | ISO-8601 UTC, e.g. `2026-10-27T00:41:02.091Z` |
| Identifiers | NF-e: 44-digit access key (`chave`) · NFS-e: RPS number (`numero`) |
| Casing | JSON field names are camelCase; statuses are lowercase |

Paths, query parameter names and header names are case-sensitive except for
HTTP headers, which Horse matches case-insensitively.

## Authentication

Send the API key in **one** of these headers on every `/v1` request:

```http
X-Api-Key: dev-key-123
```

```http
Authorization: Bearer dev-key-123
```

Keys are configured with `DFE_API_KEYS` as a comma-separated list. An empty or
blank-only list aborts startup. There is no user model, scope or rate limit
built in; the key is a shared service credential.

**Public endpoints** (no key required):

- `GET /`
- `GET /health`
- `GET /openapi.yaml`
- `GET /docs` and `GET /docs/*` (Swagger UI assets)

Everything else returns `401 unauthorized` without a valid key.

## Common headers

### Request

| Header | Required | Description |
| ------ | -------- | ----------- |
| `X-Api-Key` | one of the two | API key. |
| `Authorization` | one of the two | `Bearer <api key>`. |
| `Idempotency-Key` | recommended | Free-form key, max 128 chars. Makes retries safe for issue calls. |
| `X-Request-Id` | optional | Client correlation id. Echoed in the response and in logs. A UUID is generated when absent. |
| `Content-Type` | recommended | `application/xml` for NF-e, `application/json` for NFS-e and cancellations. |

### Response

| Header | Description |
| ------ | ----------- |
| `X-Request-Id` | Correlation id used for this request (client value or generated UUID). |
| `Idempotent-Replay` | `true` when a stored result was returned instead of calling the gateway again. |
| `Location` | On a successful issue, the resource path (e.g. `/v1/nfe/<chave>`). |
| `Content-Disposition` | `inline` for XML downloads. |
| `Access-Control-Allow-Origin` | CORS header; `*` by default (`DFE_CORS_ORIGINS`). |

## Errors

Every error uses the same envelope:

```json
{
  "error": {
    "code": "not_found",
    "message": "NFE 3526...0000 not found",
    "request_id": "c231ecdb-d2b8-4491-b680-66f08c7f74a4",
    "details": { "field": "chave", "message": "not found" }
  }
}
```

`details` is omitted when there is nothing structured to add. It is either an
object (as above), a flat object such as `{"status":"cancelled"}`, or a string.

| HTTP | `code` | When |
| ---- | ------ | ---- |
| 400 | `bad_request` | Missing body, invalid query parameter, malformed JSON, missing cancellation reason, `Idempotency-Key` longer than 128 chars. |
| 401 | `unauthorized` | Missing or invalid API key. |
| 403 | `forbidden` | NF-e `<emit><CNPJ>` differs from `DFE_EMITTER_CNPJ` when it is configured. |
| 404 | `not_found` | Unknown route, unknown document, or requested XML version unavailable. |
| 405 | `method_not_allowed` | Route exists but the method is not supported. |
| 409 | `idempotency_conflict` | The same `Idempotency-Key` was used with a different payload. |
| 409 | `not_cancellable` | Cancellation attempted on a document that is not `authorized`. |
| 413 | `payload_too_large` | Body exceeds `DFE_MAX_BODY_BYTES` (default 4 MiB). |
| 422 | `document_rejected` | The authority rejected the document. `details` contains `chave`, `status`, `cstat`, `xmotivo`. |
| 422 | validation codes | NF-e / NFS-e input failed validation; see the tables below. |
| 500 | `internal_error` | Unhandled defect. The request id is logged for investigation. |
| 501 | `not_implemented` | `POST /v1/nfe/sign` on the `mock` backend. |
| 502 | `upstream_error` | Gateway/transport failure. The document is stored as `error` and can be retried. |

### NF-e validation codes (422)

| Code | Meaning |
| ---- | ------- |
| `missing_nfe_key` | XML has no `infNFe/@Id` with `NFe` + 44 digits. |
| `invalid_nfe_key` | Key has an invalid format or check digit. |
| `missing_emit_cnpj` | XML has no `<emit><CNPJ>`. |
| `invalid_justification` | Cancellation justification shorter than 15 characters. |

### NFS-e validation codes (422)

| Code | Meaning |
| ---- | ------- |
| `missing_rps_number` | `numero` is empty. |
| `invalid_cnpj` | Provider CNPJ missing/invalid. |
| `missing_inscricao_municipal` | Provider municipal registration missing. |
| `missing_provider_name` | Provider corporate name missing. |
| `missing_taker_document` | Neither `tomador.cnpj` nor `tomador.cpf` was supplied. |
| `invalid_taker_cnpj` / `invalid_taker_cpf` | Taker document failed check-digit validation. |
| `missing_taker_name` | Taker corporate name missing. |
| `missing_item_lista_servico` | `servico.itemListaServico` missing. |
| `missing_discriminacao` | `servico.discriminacao` missing. |
| `invalid_city_code` | Service city code is not exactly 7 digits. |
| `invalid_service_value` | `servico.valores.servicos` is zero or negative. |
| `invalid_iss_rate` | `servico.valores.aliquota` is outside 0–100. |

## Resource model

### `Document` (read model)

Returned by `GET /v1/{nfe,nfse}/...` and `GET /v1/documents`.

```json
{
  "kind": "nfe",
  "chave": "35261011222333000181550010000000011000000010",
  "numero": "000000001",
  "serie": "001",
  "cnpj": "11222333000181",
  "status": "authorized",
  "cstat": 100,
  "xmotivo": "Autorizado o uso da NF-e (mock)",
  "protocolo": "120261026214102",
  "codigoVerificacao": "",
  "link": "",
  "ambiente": "homologacao",
  "backend": "mock",
  "requestId": "9e1e6d11-a903-47bc-960f-3a5391635c81",
  "createdAt": "2026-10-27T00:41:02.010Z",
  "updatedAt": "2026-10-27T00:41:02.091Z"
}
```

| Field | Notes |
| ----- | ----- |
| `kind` | `nfe` or `nfse`. |
| `chave` | NF-e access key, or the NFS-e/RPS number. |
| `numero`, `serie` | For NF-e, extracted from the access key. For NFS-e, from the RPS. |
| `cnpj` | Issuer (NF-e) or provider (NFS-e) CNPJ. |
| `status` | `processing`, `authorized`, `rejected`, `cancelled` or `error`. |
| `cstat`, `xmotivo` | Authority status code and reason. |
| `protocolo` | Authorization/cancellation protocol, when available. |
| `codigoVerificacao` | NFS-e verification code. |
| `link` | NFS-e public consultation link, when the gateway provides one. |
| `ambiente` | `homologacao` or `producao`. |
| `backend` | `mock` or `acbr`. |
| `requestId` | Request that created the current state. |
| `createdAt`, `updatedAt` | ISO-8601 UTC timestamps. |

### `IssueResult` (write model)

Returned by issue and cancel operations. It is the same data as `Document`
minus `backend`, `requestId`, `createdAt` and `updatedAt`, plus `replayed`:

```json
{
  "kind": "nfe",
  "chave": "35261011222333000181550010000000011000000010",
  "numero": "000000001",
  "serie": "001",
  "cnpj": "11222333000181",
  "status": "authorized",
  "cstat": 100,
  "xmotivo": "Autorizado o uso da NF-e (mock)",
  "protocolo": "120261026214102",
  "codigoVerificacao": "",
  "link": "",
  "ambiente": "homologacao",
  "replayed": false
}
```

Issue returns `201 Created` for a new authorized document, `200 OK` for a
replay or cancellation, and `422 document_rejected` for an authority rejection.
A replay carries `Idempotent-Replay: true` and `"replayed": true`.

### `Event`

`GET .../events` returns an array:

```json
[
  {
    "type": "issue",
    "cstat": 100,
    "xmotivo": "Autorizado o uso da NF-e (mock)",
    "protocolo": "120261026214102",
    "created_at": "2026-10-27T00:41:02.091Z"
  }
]
```

| `type` | Recorded when |
| ------ | ------------- |
| `issue` | Gateway answered (authorized or rejected). |
| `issue_error` | Gateway call raised (document marked `error`). |
| `cancel` | Cancellation accepted. |
| `cancel_rejected` | Gateway rejected the cancellation. |
| `cancel_error` | Cancellation call raised. |

## Endpoint summary

| Method | Path | Auth | Purpose |
| ------ | ---- | ---- | ------- |
| GET | `/` | no | Service metadata |
| GET | `/health` | no | Liveness + database check |
| GET | `/openapi.yaml` | no | OpenAPI 3.0 contract |
| GET | `/docs` | no | Swagger UI |
| GET | `/v1/nfe/status` | yes | SEFAZ service status |
| POST | `/v1/nfe` | yes | Issue an NF-e |
| POST | `/v1/nfe/sign` | yes | Sign an NF-e XML (ACBr only) |
| GET | `/v1/nfe/{chave}` | yes | Read an NF-e |
| GET | `/v1/nfe/{chave}/xml` | yes | Download NF-e XML |
| GET | `/v1/nfe/{chave}/events` | yes | NF-e event trail |
| POST | `/v1/nfe/{chave}/cancel` | yes | Cancel an NF-e |
| POST | `/v1/nfse` | yes | Issue an NFS-e |
| GET | `/v1/nfse/{numero}` | yes | Read an NFS-e |
| GET | `/v1/nfse/{numero}/xml` | yes | Download NFS-e XML |
| GET | `/v1/nfse/{numero}/events` | yes | NFS-e event trail |
| POST | `/v1/nfse/{numero}/cancel` | yes | Cancel an NFS-e |
| GET | `/v1/documents` | yes | List/filter documents |
| GET | `/v1/stats` | yes | Aggregated counters |

## System endpoints

### `GET /`

```json
{
  "service": "dfe-api",
  "version": "1.0.0",
  "backend": "mock",
  "environment": "homologacao",
  "docs": "/docs",
  "openapi": "/openapi.yaml"
}
```

### `GET /health`

Returns `200` when the database is reachable, `503` otherwise. The body is
always the same shape:

```json
{
  "status": "ok",
  "backend": "mock",
  "database": "ok",
  "version": "1.0.0",
  "time": "2026-10-27T00:31:51.672Z"
}
```

### `GET /openapi.yaml`

Serves `docs/openapi.yaml` as `application/yaml; charset=utf-8`. Set
`DFE_OPENAPI_FILE` to serve a different file.

### `GET /docs`

Swagger UI page. It loads `/openapi.yaml` and uses the vendored
`swagger-ui-dist` assets under `vendor/swagger-ui` (version pinned in
`api/src/DFe.Swagger.pas`). No internet access is required at runtime.

## NF-e endpoints

### `POST /v1/nfe` — issue

Issues an NF-e from a **signed XML** (canonical `infNFe`). The mock backend
does not validate the XML signature; the ACBr backend does.

```bash
curl -s -X POST http://localhost:8080/v1/nfe \
  -H 'X-Api-Key: dev-key-123' \
  -H 'Content-Type: application/xml' \
  -H 'Idempotency-Key: demo-nfe-1' \
  --data-binary @examples/nfe.xml
```

Rules:

- Body must be the NF-e XML; `infNFe/@Id` must be `NFe` + 44 digits.
- The key check digit is validated.
- `<emit><CNPJ>` is required. If `DFE_EMITTER_CNPJ` is set, it must match
  (otherwise `403 forbidden`).
- `numero` and `serie` are derived from the access key (positions 23–25 and
  26–34), so the XML and the stored row always agree.
- `DFE_NFE_SINCRONO` controls synchronous vs. asynchronous authorization for
  the ACBr backend; the mock backend always answers synchronously.

Responses: `201` authorized (new), `200` replayed, `422 document_rejected`
rejected, `502 upstream_error` transport failure. Rejections and errors are
persisted and can be inspected or retried.

### `POST /v1/nfe/sign` — sign

Signs an NF-e XML with the configured certificate and returns the signed XML.

- `mock`: always `501 not_implemented`.
- `acbr`: returns `application/xml`.

```bash
curl -s -X POST http://localhost:8080/v1/nfe/sign \
  -H 'X-Api-Key: dev-key-123' \
  -H 'Content-Type: application/xml' \
  --data-binary @examples/nfe.xml
```

### `GET /v1/nfe/status` — SEFAZ status

```json
{
  "online": true,
  "uf": "SP",
  "ambiente": "homologacao",
  "versao": "4.00",
  "cstat": 107,
  "xmotivo": "Servico em Operacao (mock)",
  "tempo": 42
}
```

`tempo` is the gateway round-trip in milliseconds (mock value).

### `GET /v1/nfe/{chave}` — read

Returns the `Document` for the 44-digit key. `404 not_found` when absent.

### `GET /v1/nfe/{chave}/xml` — download XML

Query parameter:

| Name | Values | Default |
| ---- | ------ | ------- |
| `version` | `sent`, `authorized` | authorized when stored, otherwise sent |

- `sent`: the XML exactly as posted.
- `authorized`: the protocol/return XML (`nfeProc` for a real authorization).
- After cancellation, `authorized` still returns the authorized document; the
  cancellation event is in the event trail.

Response is `application/xml` with `Content-Disposition: inline`.

### `GET /v1/nfe/{chave}/events` — event trail

Returns the `Event` array in insertion order.

### `POST /v1/nfe/{chave}/cancel` — cancel

Body:

```json
{ "justificativa": "Cancelamento solicitado pelo cliente para teste" }
```

`motivo` is accepted as an alias. The justification must have at least 15
characters. Only `authorized` documents can be cancelled; cancelling an
already cancelled document replays the stored result.

```bash
curl -s -X POST \
  http://localhost:8080/v1/nfe/35261011222333000181550010000000011000000010/cancel \
  -H 'X-Api-Key: dev-key-123' \
  -H 'Content-Type: application/json' \
  -d '{"justificativa":"Cancelamento solicitado pelo cliente para teste"}'
```

Response: `200` with the `IssueResult` (`status: cancelled`, typically
`cstat: 135`). A gateway rejection is `422 document_rejected`.

## NFS-e endpoints

### `POST /v1/nfse` — issue

Body is JSON (see [NFS-e request body](#nfs-e-request-body)). The service
builds the RPS, calls the gateway and stores the NFS-e.

```bash
curl -s -X POST http://localhost:8080/v1/nfse \
  -H 'X-Api-Key: dev-key-123' \
  -H 'Content-Type: application/json' \
  -H 'Idempotency-Key: demo-nfse-1' \
  --data-binary @examples/nfse.json
```

The RPS `numero` is the resource id (`chave` and `numero` in the response), so
re-posting the same number returns the stored document.

### `GET /v1/nfse/{numero}` — read

Returns the `Document`. Lookup ignores non-digits in `numero`.

### `GET /v1/nfse/{numero}/xml` — download XML

Same `version` query as NF-e:

- `sent`: the RPS XML built from the JSON.
- `authorized` (default): the NFS-e XML returned by the gateway.

### `GET /v1/nfse/{numero}/events` — event trail

Same `Event` array as NF-e.

### `POST /v1/nfse/{numero}/cancel` — cancel

Body:

```json
{
  "motivo": "Servico cancelado a pedido do tomador",
  "codigo": "0119ECB6"
}
```

`justificativa` is accepted as an alias for `motivo`; `codigoVerificacao` as an
alias for `codigo`. `motivo` is required. When `codigo` is omitted the stored
verification code is used. Only `authorized` documents can be cancelled; a
replay of an already cancelled document returns the stored result.

## Query and statistics endpoints

### `GET /v1/documents` — list

| Query | Type | Default | Description |
| ----- | ---- | ------- | ----------- |
| `kind` | string | all | `nfe` or `nfse`. |
| `status` | string | all | `processing`, `authorized`, `rejected`, `cancelled`, `error`. |
| `limit` | integer | 50 | 1–200. |
| `offset` | integer | 0 | Zero or positive. |

```json
{
  "data": [ { "...": "Document" } ],
  "limit": 50,
  "offset": 0,
  "count": 1
}
```

Invalid `kind`, `status`, `limit` or `offset` returns `400 bad_request`.
Unknown fields and values are not silently ignored.

### `GET /v1/stats` — counters

```json
{
  "total": 3,
  "byKind": { "nfe": 2, "nfse": 1 },
  "byStatus": { "processing": 0, "authorized": 2, "rejected": 0, "cancelled": 1, "error": 0 },
  "nfe": { "total": 2, "processing": 0, "authorized": 1, "rejected": 0, "cancelled": 1, "error": 0 },
  "nfse": { "total": 1, "processing": 0, "authorized": 1, "rejected": 0, "cancelled": 0, "error": 0 }
}
```

## NFS-e request body

All monetary values are numbers; dates are `YYYY-MM-DD`. Unknown JSON fields
are ignored, but missing required fields fail validation.

```json
{
  "numero": "1",
  "serie": "1",
  "tipo": "1",
  "dataEmissao": "2026-10-26",
  "competencia": "2026-10-01",
  "naturezaOperacao": "1",
  "regimeEspecialTributacao": "0",
  "simplesNacional": false,
  "incentivadorCultural": false,
  "producao": false,
  "lote": "1",
  "informacoesAdicionais": "Servico prestado conforme contrato 123/2026.",
  "prestador": {
    "cnpj": "11222333000181",
    "inscricaoMunicipal": "12345678",
    "razaoSocial": "Empresa Exemplo LTDA",
    "nomeFantasia": "Exemplo",
    "email": "fiscal@exemplo.com.br",
    "telefone": "1133334444",
    "endereco": {
      "logradouro": "Av. Paulista",
      "numero": "1000",
      "complemento": "Sala 10",
      "bairro": "Bela Vista",
      "codigoMunicipio": "3550308",
      "municipio": "Sao Paulo",
      "uf": "SP",
      "cep": "01310100"
    }
  },
  "tomador": {
    "cnpj": "22333444000181",
    "razaoSocial": "Cliente Exemplo LTDA",
    "email": "compras@cliente.com.br",
    "telefone": "1144445555",
    "endereco": {
      "logradouro": "Av. Cliente",
      "numero": "200",
      "bairro": "Centro",
      "codigoMunicipio": "3550308",
      "municipio": "Sao Paulo",
      "uf": "SP",
      "cep": "02002000"
    }
  },
  "servico": {
    "itemListaServico": "1.07",
    "codigoCnae": "6201500",
    "codigoTributacaoMunicipio": "620150001",
    "discriminacao": "Desenvolvimento de software sob encomenda.",
    "codigoMunicipio": "3550308",
    "municipioIncidencia": "3550308",
    "exigibilidadeISS": "1",
    "valores": {
      "servicos": 2500.00,
      "deducoes": 0.00,
      "pis": 0.00,
      "cofins": 0.00,
      "inss": 0.00,
      "ir": 0.00,
      "csll": 0.00,
      "outrasRetencoes": 0.00,
      "descontoIncondicionado": 0.00,
      "descontoCondicionado": 0.00,
      "issRetido": false,
      "aliquota": 5.00
    }
  }
}
```

### Required fields

| Path | Rule |
| ---- | ---- |
| `numero` | RPS number; digits are used for the resource id. |
| `tomador.cnpj` or `tomador.cpf` | Valid check digits. |
| `tomador.razaoSocial` | Non-empty. |
| `servico.itemListaServico` | Non-empty. |
| `servico.discriminacao` | Non-empty. |
| `servico.valores.servicos` | Greater than zero. |
| `servico.valores.aliquota` | 0–100. |

### Defaults

| Field | Default |
| ----- | ------- |
| `serie`, `tipo`, `naturezaOperacao` | `"1"` |
| `regimeEspecialTributacao` | `"0"` |
| `dataEmissao` | Today |
| `competencia` | First day of the current month |
| `lote` | `DFE_NFSE_LOTE` (fallback `"1"`) |
| `prestador` (object absent) | `DFE_EMITTER_CNPJ`, `DFE_EMITTER_IM`, `DFE_EMITTER_NAME`, `DFE_EMITTER_EMAIL` |
| `prestador.cnpj` / `inscricaoMunicipal` / `razaoSocial` (object present) | Fall back individually to the `DFE_EMITTER_*` values |
| `servico.codigoMunicipio` | `DFE_NFSE_CITY_CODE` |

The provider CNPJ must be valid even when it comes from configuration. When
`DFE_NFSE_CITY_CODE` is used it must contain 7 digits.

## Idempotency and retries

Issuing is not blindly repeatable; the API makes it safe:

1. **`Idempotency-Key`** (recommended, max 128 chars): the first successful
   row stores the key and a hash of the canonical payload.
   - Same key + same payload → the stored result is returned with `200` and
     `Idempotent-Replay: true`.
   - Same key + different payload → `409 idempotency_conflict`.
2. **Natural key** (`chave` for NF-e, `numero` for NFS-e): posting the same
   document without a key also replays the stored result.
3. **Retry after failure**: a document in `processing` or `error` is retried
   in place when the same key/natural key is posted again. The row is reused;
   a new row is never created. New events (`issue`/`issue_error`) are appended.
4. **Rejection** is a terminal, replayable state: re-posting the same rejected
   document returns `422 document_rejected` with the stored `cstat`/`xmotivo`.
5. **Cancellation** replays the stored cancelled result (`200`).

The identity and payload of a stored row are never overwritten by a different
payload under the same key; that is what produces `idempotency_conflict`.

## Document lifecycle

```text
                 ┌─────────────┐
   POST issue ──►│ processing  │
                 └──────┬──────┘
          gateway ok    │    gateway error
        ┌───────────────┼────────────────┐
        ▼               ▼                ▼
  ┌───────────┐   ┌───────────┐    ┌─────────┐
  │ authorized│   │ rejected  │    │  error  │──┐ retry (same key)
  └─────┬─────┘   └───────────┘    └─────────┘◄─┘
        │ cancel
        ▼
  ┌───────────┐
  │ cancelled │
  └───────────┘
```

- `processing`: row created before the gateway call. In practice only visible
  if the process dies mid-call (operations are serialized).
- `authorized`: authority accepted the document.
- `rejected`: authority refused it; `cstat`/`xmotivo` explain why.
- `error`: gateway/transport failure; retry with the same key or natural key.
- `cancelled`: cancellation accepted. The authorized XML and identity are
  preserved.

Cancellation never deletes rows, XML or events.

## Mock backend

`DFE_BACKEND=mock` (default) simulates the tax authority locally. It requires
no certificate, no SEFAZ access and no ACBr installation. Responses are
labelled `(mock)` in `xmotivo` and `backend` is `mock`.

Deterministic triggers for tests, matched case-insensitively in the NF-e XML:

| Payload contains | Result |
| ---------------- | ------ |
| `MOCK-REJECT` | `422 document_rejected`, `status: rejected`, `cstat: 539` |
| `MOCK-ERROR` | `502 upstream_error`; document stored as `error` and retryable |
| anything else | `201 authorized`, `cstat: 100`, synthetic protocol |

`examples/nfe-reject.xml` and `examples/nfe-error.xml` already contain the
triggers. Mock NFS-e always authorizes with `cstat: 100` and generates a
verification code from a UUID; the `link` points at `mock.local`.

Mock state is the SQLite database only; restarting the server keeps documents.

## Limits, timeouts and concurrency

| Setting | Default | Effect |
| ------- | ------- | ------ |
| `DFE_MAX_BODY_BYTES` | `4194304` (4 MiB) | Bodies above this get `413 payload_too_large`. Minimum 1024. |
| `DFE_TIMEOUT_MS` | `30000` | Gateway/ACBr timeout (ACBr backend). |
| `DFE_RETRIES` | `2` | ACBr transport retries (ACBr backend). |
| `DFE_CORS_ORIGINS` | `*` | Allowed origins; comma-separated or `*`. |
| `DFE_LOG_LEVEL` | `info` | `debug`, `info`, `warn`, `error`. |

Issuing and cancelling are serialized in-process with a critical section, so
one process performs one gateway operation at a time. List/read/health calls
are not blocked by that lock. The SQLite connection is also serialized.

Documentation assets are pinned to `swagger-ui-dist` 5.17.14 under
`vendor/swagger-ui`; set `DFE_SWAGGER_DIR` to serve them from another
directory.

## OpenAPI and Swagger

Three representations of the same contract:

| Representation | Location | Notes |
| -------------- | -------- | ----- |
| OpenAPI 3.0 (YAML) | `/openapi.yaml` and `docs/openapi.yaml` | Source of truth, 18 paths. |
| Swagger UI | `/docs` | Loads `/openapi.yaml`; public. |
| Markdown | this file | Narrative reference with examples. |

Swagger UI has an **Authorize** button wired to the `ApiKeyAuth` /
`BearerAuth` security schemes. Enter the API key once and click **Authorize**;
the browser then sends it on every "Try it out" call. `persistAuthorization`
is enabled, so the key survives page reloads in that browser.

The raw spec is also usable by code generators:

```bash
npx @openapitools/openapi-generator-cli generate \
  -i http://localhost:8080/openapi.yaml \
  -g typescript-fetch -o ./client
```

`DFE_OPENAPI_FILE` overrides the file served by `/openapi.yaml`.

## Troubleshooting

| Symptom | Likely cause / fix |
| ------- | ------------------ |
| `401 unauthorized` on `/v1/...` | Missing/incorrect key; check `DFE_API_KEYS` and the `X-Api-Key` header. |
| Server exits at startup with `DFE_API_KEYS is empty` | Set at least one non-blank key; `,` alone is rejected. |
| `502 upstream_error` in mock | The XML contains `MOCK-ERROR`; re-post the same key to retry, or remove the marker. |
| `422 document_rejected` with `cstat: 539` | The XML contains `MOCK-REJECT`; replace the file. |
| `409 not_cancellable` | The document is not `authorized` yet (e.g. rejected, error or already cancelled). |
| `404` on `/docs/...` | `vendor/swagger-ui` was not deployed; copy it next to the binary or set `DFE_SWAGGER_DIR`. |
| `503 degraded` from `/health` | SQLite file/directory is not writable or the library is missing. |
| Real SEFAZ calls fail with `-dUSE_ACBR` | Certificate, schemas and ACBr packages are not configured; see README. |

For deployment, environment variables and the ACBr build, see
[`README.md`](../README.md).

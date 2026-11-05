# 09 — Testes automatizados da API (jornada completa)

## 1. Objetivo

Garantir, a cada push e pull request, que a API funciona de ponta a ponta no fluxo principal do negócio:

**signup → signin → cadastro de produtos → compra (entrada no estoque) → venda (saída do estoque) → conferência do estoque**

O teste roda sem intervenção manual, a partir de um banco vazio, e falha se qualquer status HTTP, saldo, custo, total ou lançamento divergir dos valores esperados da §4.

Complementa os testes unitários e de integração por recurso descritos em [02-api.md §14](02-api.md#14-testes-da-api).

> **API Go.** Os testes descritos aqui são os da API Rust, arquivada em `backend/`. Eles continuam sendo a especificação executável do contrato: com `API_BIN` apontando para o binário da API Go, cada teste sobe esse binário numa porta livre em vez da API Rust, e os que dependem do código Rust (seus jobs, seu pool, `tenant_id`) se pulam (`external()` em `tests/support/mod.rs`). A API Go tem também os seus testes, `go test ./...` em `api/` (§7).

## 2. Uma execução: `cargo test`

| Ferramenta | Onde roda | O que garante |
|-----------|-----------|---------------|
| `cargo test` com `#[tokio::test]`: cada teste sobe a API (`decisao::app`, o mesmo roteador do binário) numa porta livre e a chama por HTTP (`reqwest`), com um PostgreSQL 18 próprio, `MemoryStorage` e mailer mock | `cargo test` em `backend/` (local e CI) | Regras de negócio e valores exatos, com acesso ao banco para asserções internas (`audit_record`, `email_outbox`, chaves do storage), pelas mesmas migrations e com um usuário do banco sem superusuário, como em produção |

Os testes exercitam o mesmo código do binário de produção, por HTTP de verdade; a imagem é validada pelo `HEALTHCHECK`. Um teste de fumaça contra a imagem (RustFS e Mailpit em containers) está **previsto** no CI (§8).

## 3. Estrutura e infraestrutura de teste

```
backend/tests/
├── support/mod.rs           # PostgreSQL da execução (embarcado ou TEST_DATABASE_ADMIN_URL), chaves do JWT,
│                            # Api (a API numa porta livre: get/post/put/delete/send/download, signup, signin,
│                            # member, invite, mailed_token, execute), Session, Reply (expect, problem, invalid),
│                            # s/at/all/find (caminhos no JSON), cnpj()/numeric_cnpj(), uuid_v7(), stubs das consultas externas
└── api/                     # um binário de teste (main.rs declara os módulos)
    ├── auth.rs, membership.rs
    ├── registers.rs, catalog.rs, partners.rs, products.rs, util.rs
    ├── stock.rs, purchases.rs                 # custo médio e concorrência no saldo (§5.1)
    ├── sales.rs, finance.rs, service_orders.rs
    ├── reports.rs                             # JSON, CSV e PDF (texto lido com pdf-extract) e dashboard
    ├── problem.rs, mail.rs, docs.rs, demo.rs
    └── tenancy.rs                             # §5.2
```

Os passos da jornada da §4 estão cobertos pelos testes por módulo. Um `journey.rs` com a jornada inteira, em ordem e num teste só, está **previsto**.

### 3.1 Infraestrutura

`Api::start()` (ou `Api::with(&[("VARIÁVEL", "valor")])`, para mudar uma setting) monta as `Settings` do teste e sobe a API:

```text
STORAGE_BACKEND=memory
MAIL_MOCK=true
JOBS_ENABLED=false
DATABASE_MAX_CONNECTIONS=5
BRASILAPI_URL, VIACEP_URL, IBGE_URL → stubs locais (contam as chamadas de CNPJ)
```

Regras:
- **Banco:** na primeira chamada, o suporte sobe um PostgreSQL 18 dos binários do embedded-postgres (`~/.cache/embedded-postgres-go/embedded-postgres-binaries-linux-<amd64|arm64v8>-18.6.0.txz`, pela arquitetura da máquina) numa porta livre, parado quando o processo de teste termina; ou usa o servidor de `TEST_DATABASE_ADMIN_URL` (uma URL de superusuário), onde cada execução cria o próprio database. Cria uma role **sem superusuário** para a API, igual a produção (arquivo 03 §13), e aplica as migrations. Não precisa de Docker. As chaves do JWT são geradas com `openssl` (o `xz` e o `openssl` precisam estar instalados).
- **Isolamento entre testes:** cada teste cria as próprias empresas (signup com CNPJ e e-mail únicos, `api.signup`), então os testes não dependem de ordem nem de banco limpo e rodam em paralelo. Como todas as empresas ficam nas mesmas tabelas, isso também exercita o isolamento por `tenant_id` em todo teste.
- **Relógio:** não há relógio fixo; a API usa `ids::now()`/`ids::today()` no fuso de São Paulo (UTC−3), e os testes calculam as datas esperadas a partir de hoje. Um relógio injetável, para fixar `2026-10-20T12:00:00-03:00`, está **previsto** com o `journey.rs`.
- Nenhum `sleep` para esperar: o e-mail é verificado lendo `email_outbox` (`api.mailed_token`), e os jobs são chamados direto (`tests/api/mail.rs`).
- Rate limit: não há na API (fica na CDN, §5.5), então os testes podem repetir chamadas de auth do mesmo IP sem limite.
- Logs: desligados por padrão; `RUST_LOG=debug cargo test` mostra os da API.

### 3.2 Dados de teste

- CNPJ do tenant: gerado com dígitos verificadores válidos, **alfanumérico** por padrão (`cnpj()`, ex.: `12ABC34501DE35`) e numérico nos testes que cobrem o formato antigo (`numeric_cnpj()`).
- E-mails: `owner+<uuid>@e2e.test`.
- Código de barras: EAN-13 válido.
- Senha: `Senha@E2e2026` (inclui caractere especial, que a API deve aceitar).
- Nunca usar CNPJ/CPF de pessoas ou empresas reais.

## 4. Jornada principal

Valores monetários e quantidades são comparados como **string decimal exata** (`"175.10"`, `"11.1665"`). Cada passo registra o `requestId` da resposta no log do teste para facilitar o diagnóstico.

### Passo 0 — Saúde

| Requisição | Esperado |
|------------|----------|
| `GET /health/live` | `200` |
| `GET /health/ready` | `200` (só o banco; não há check do storage, 02 §13) |
| `GET /openapi/v1.json` | `200`, documento OpenAPI com as rotas `/v1/*` |
| `GET /docs` | `200`, `Content-Type: text/html` (Scalar UI) |
| `GET /v1/enums` com `Accept-Encoding: gzip` | `200`, `Content-Encoding: gzip` (só contra a API Go, `API_BIN`: na Rust a compressão é do HAProxy) |
| `OPTIONS /v1/products` com `Origin: <WEB_URL>` | sem headers `Access-Control-*` com `CORS_ENABLED=false` (`02-api.md` §3) |

### Passo 1 — Signup

| Requisição | Esperado |
|------------|----------|
| `POST /auth/signup` (usuário + empresa, exemplo de [04 §3](04-endpoints-e-regras.md#3-autenticação-e-conta)) | `201`; `accessToken`, `refreshToken`; `company.cnpj` = CNPJ normalizado; `roles = ["owner"]` |
| repetir o mesmo signup | `409 company_already_registered` |
| signup com CNPJ inválido | `422 validation_error` com erro em `company.cnpj` |

Asserções do seed (com o token do signup):

| Requisição | Esperado |
|------------|----------|
| `GET /stores` | 1 loja `Matriz`, `isHeadquarters = true` |
| `GET /warehouses` | 1 depósito `Principal`, `isDefault = true` — guardar `warehouseId` |
| `GET /units?code=UN` | 1 unidade — guardar `unitId` |
| `GET /payment-methods` | contém `Dinheiro` (`cash`) e `PIX` (`pix`) — guardar os ids |
| `GET /payment-terms` | contém `30 dias` — guardar `paymentTermId` |
| `GET /financial-accounts` | contém `Caixa da loja` (`cash`) |
| Banco: `SELECT uuid_extract_version(id) FROM companies, users, stores` | todos `7` |

### Passo 2 — Signin e sessão

| Requisição | Esperado |
|------------|----------|
| `POST /auth/signin` com senha errada | `401 invalid_credentials` (mensagem genérica) |
| `POST /auth/signin` correto | `200`; novo par de tokens |
| `GET /auth/me` | `roles` contém `owner`; `company.cnpj` correto |
| `GET /products` sem token | `401` |
| `POST /auth/refresh` com o refresh atual | `200`; novo refresh diferente do anterior |
| `POST /auth/refresh` reutilizando o refresh **anterior** | `401`; e o refresh mais novo também passa a ser recusado (família revogada) |
| `POST /auth/signin` de novo | `200` — seguir a jornada com este token |

### Passo 3 — Cadastro de produtos

| Requisição | Esperado |
|------------|----------|
| `POST /product-categories` `{ name: "Acessórios" }` | `201` — `categoryId` |
| `PUT /product-categories/{categoryId}/image` (PNG 800×600 sem transparência) | `200`; `imagePath` começa com `<tenantId>/product-categories/<categoryId>/` (`tenantId` = id da empresa) e termina em `.jpg`; `imageUrl` acessível (`GET` → `200`, `Content-Type: image/jpeg`) |
| `POST /brands` `{ name: "Genérica" }` | `201` |
| `POST /products` A: `{ sku: "CABO-001", name: "Cabo USB-C", barcode: <EAN-13>, unitId, categoryId, salePrice: "29.90", controlsStock: true }` | `201` — `productA` |
| `POST /products` B: `{ sku: "CARR-001", name: "Carregador 20W", unitId, categoryId, salePrice: "89.90" }` | `201` — `productB` |
| `POST /products` C: `{ kind: "service", sku: "SERV-001", name: "Instalação", unitId, salePrice: "50.00", controlsStock: false }` | `201` — `serviceC` |
| `POST /products` com SKU `CABO-001` repetido | `409` sem corpo (violação de unicidade, `02-api.md` §8.2) |
| `PUT /products/{productA}/image` | `200`; objeto existe no storage com a chave de `imagePath` |
| `GET /products/lookup?code=<EAN-13>` | `200`, `id = productA` |
| `GET /products?name:contains=cabo` | array com 1 item; `X-Total-Count: 1` |
| `GET /products/{productA}/stock` | saldo `"0.0000"` no depósito principal |

### Passo 4 — Compra e entrada no estoque

Fornecedor: `POST /partners { personType: "company", document: <CNPJ válido>, name: "Distribuidora Teste", isCustomer: false, isSupplier: true }` → `supplierId`.

**Compra 1** (com frete):

| Requisição | Esperado |
|------------|----------|
| `POST /purchase-orders` `{ supplierId, storeId, warehouseId, paymentTermId, freightAmount: "10.00", items: [A 10 × "10.00", B 5 × "40.00"] }` | `201`; `status = draft`; `subtotal = "300.00"`, `total = "310.00"`; `code = "PC-000001"` |
| `POST /purchase-orders/{id}/send` | `200`, `status = sent` |
| `POST /purchase-orders/{id}/receive` | `201`, recebimento em `draft` com os 2 itens e saldo a receber |
| `POST /purchase-receipts/{id}/confirm` `{ invoiceNumber: "1234", invoiceDate: "2026-10-20" }` | `200`, `status = confirmed` |
| `GET /purchase-orders/{id}` | `status = received`; `receivedQuantity` = quantidade pedida nos 2 itens |
| `GET /products/{productA}/stock` | `quantity = "10.0000"`, `averageCost = "10.3330"` (frete rateado: A recebe `3.33`) |
| `GET /products/{productB}/stock` | `quantity = "5.0000"`, `averageCost = "41.3340"` (B recebe `6.67`, último item absorve o centavo) |
| `GET /financial-titles?kind=payable&sourceType=purchase_receipt&sourceId=<receiptId>` | 1 título `total = "310.00"`, `status = open`, 1 parcela com vencimento `2026-11-19` |

**Compra 2** (custo médio ponderado):

| Requisição | Esperado |
|------------|----------|
| novo pedido `A 10 × "12.00"` sem frete → send → receive → confirm | `200` |
| `GET /products/{productA}/stock` | `quantity = "20.0000"`, `averageCost = "11.1665"` (`(10 × 10.3330 + 10 × 12.0000) / 20`) |
| `GET /products/{productA}` | `costPrice = "12.0000"` (último custo), `averageCost = "11.1665"` |

### Passo 5 — Caixa

| Requisição | Esperado |
|------------|----------|
| `POST /sales-orders` com pagamento em dinheiro **sem** caixa aberto | `409 cash_session_closed` |
| `POST /cash-sessions/open { storeId, financialAccountId: <Caixa da loja>, openingAmount: "100.00" }` | `201`, `status = open` |
| `GET /cash-sessions/current?storeId=` | `200`, mesma sessão |

### Passo 6 — Venda (PDV)

**Venda 1:**

```json
POST /sales-orders
{
  "channel": "pos", "storeId": "<storeId>", "customerId": null, "complete": true,
  "items": [
    { "productId": "<productA>", "quantity": "3", "unitPrice": "29.90" },
    { "productId": "<productB>", "quantity": "1", "unitPrice": "89.90", "discountPercent": "5" }
  ],
  "payments": [
    { "paymentMethodId": "<pix>",  "amount": "100.00" },
    { "paymentMethodId": "<cash>", "amount": "75.10", "receivedAmount": "80.00" }
  ]
}
```

| Verificação | Esperado |
|-------------|----------|
| Resposta | `201`; `status = completed`; `subtotal = "179.60"`; `discountAmount = "4.50"` (5% de 89,90 = 4,495 → HALF_UP); `total = "175.10"`; `changeAmount = "4.90"`; `totalCost = "74.83"`; `code = "PV-000001"` |
| Itens | A `total = "89.70"`, `unitCost = "11.1665"`; B `total = "85.40"`, `unitCost = "41.3340"` |
| `GET /products/{productA}/stock` | `quantity = "17.0000"`, `averageCost = "11.1665"` (saída não altera o custo médio) |
| `GET /products/{productB}/stock` | `quantity = "4.0000"` |
| `GET /financial-titles?kind=receivable&sourceType=sales_order&sourceId=<venda1>` | soma de `totalAmount` = `"175.10"`; todos `status = paid` |
| Venda com total errado nos pagamentos (`amount` somando `170.00`) | `422 validation_error` em `payments`; estoque inalterado |

**Venda sem estoque suficiente:**

| Requisição | Esperado |
|------------|----------|
| venda PDV de A `quantity: "18"` | `409 insufficient_stock` listando `productA` (disponível `17.0000`) |
| `GET /products/{productA}/stock` | ainda `17.0000` (transação revertida) |
| `GET /stock/movements?productId=<productA>` | nenhum movimento novo |

**Reserva (orçamento → pedido confirmado):**

| Requisição | Esperado |
|------------|----------|
| `POST /sales-orders { status: "quote", items: [B 2 × "89.90"] }` | `201`, `status = quote`, `code = "ORC-000001"` |
| `POST /sales-orders/{id}/confirm` | `200`, `status = confirmed` |
| `GET /products/{productB}/stock` | `quantity = "4.0000"`, `reserved = "2.0000"`, `available = "2.0000"` |
| venda PDV de B `quantity: "3"` | `409 insufficient_stock` (disponível 2) |
| `POST /sales-orders/{id}/cancel { reason: "Cliente desistiu" }` | `200`; B `reserved = "0.0000"`, `available = "4.0000"` |

**Venda 2 e cancelamento com estorno:**

| Requisição | Esperado |
|------------|----------|
| venda PDV de A `1 × "29.90"`, pagamento em dinheiro `"29.90"` | `201`; A `quantity = "16.0000"` |
| `POST /sales-orders/{venda2}/cancel { reason: "Erro de digitação" }` | `200`, `status = cancelled` |
| `GET /products/{productA}/stock` | `quantity = "17.0000"` |
| `GET /financial-titles?sourceType=sales_order&sourceId=<venda2>` | `status = cancelled`; transação de estorno (`kind = reversal`) no caixa |

### Passo 7 — Fechamento de caixa

| Requisição | Esperado |
|------------|----------|
| `GET /cash-sessions/{id}/summary` | dinheiro `"75.10"` (venda 2 entrou e foi estornada), PIX `"100.00"`, esperado em dinheiro `"175.10"` (`100.00 + 75.10`) |
| `POST /cash-sessions/{id}/close { closingAmountDeclared: "175.10" }` | `200`, `status = closed`, `difference = "0.00"` |

### Passo 8 — Conferência do estoque

| Requisição | Esperado |
|------------|----------|
| `GET /stock/balances?warehouseId=<principal>&nonZero=true` | 2 linhas: A `17.0000`, B `4.0000`; serviço C não aparece |
| `GET /products/{productA}/movements` (ordem cronológica) | 5 movimentos: `purchase +10 → 10`, `purchase +10 → 20`, `sale −3 → 17`, `sale −1 → 16`, `sale_return +1 → 17` (`balanceAfter` em cada um) |
| `GET /products/{productB}/movements` | `purchase +5 → 5`, `sale −1 → 4` (a reserva não gera movimento) |
| `GET /reports/stock-valuation?warehouseId=<principal>` | A `"189.83"`, B `"165.34"`, total `"355.17"` |
| `GET /reports/stock-valuation?warehouseId=<principal>&format=pdf` | `200`, `Content-Type: application/pdf`, `Content-Disposition: attachment; filename="valorizacao-do-estoque-…pdf"`, corpo começa com `%PDF`; texto extraído (PDFBox) contém o nome fantasia, `R$ 189,83`, `R$ 165,34` e `R$ 355,17` |
| `GET /reports/abc-curve?dateFrom=2026-10-20&dateTo=2026-10-20&criterion=revenue` | A: valor `"89.70"`, `51.23%`, acumulado `51.23%`, classe `A`; B: `"85.40"`, `48.77%`, acumulado `100.00%`, classe `C`; serviço C não aparece (venda 2 cancelada não conta) |
| o mesmo com `format=pdf` | `200`, PDF cujo texto contém `Curva ABC`, `51,23%` e `100,00%` |
| `GET /reports/price-list?format=pdf` | `200`, PDF com `CABO-001` e `R$ 29,90`, **sem** coluna de custo (owner sem `withCost=true`) |
| `GET /reports/sales?dateFrom=2026-01-01&dateTo=2027-06-30` | `422 validation_error` (período acima de 366 dias) |
| `GET /reports/low-stock` | vazio (estoque mínimo 0) |
| `PUT /products/{productA}` (registro completo com `minStock: "20"`) → `GET /reports/low-stock` | contém A |
| Banco: soma de `stock_movements` (entradas − saídas) por produto | igual a `stock_balances.quantity` (A 17, B 4) |
| `GET /financial-titles?kind=payable&status=open` | soma `"430.00"` (`310.00 + 120.00`) |

### Passo 9 — Revisões, exclusão e restauração

| Requisição | Esperado |
|------------|----------|
| `PUT /products/{productA}` (registro completo com `salePrice: "31.90"`) | `200` |
| `GET /products/{productA}/revisions` | do mais antigo para o mais novo: `type = "create"` com `data.salePrice = "29.90"` e, por último, `type = "update"` com `data.salePrice = "31.90"`; `userId` do owner em ambos |
| `DELETE /products/{productA}` | `409 cannot_delete` (tem saldo) |
| `DELETE /products/{serviceC}` | `204`; some de `GET /products`; aparece em `GET /products/trash` com `type = "delete"`, `userId` do owner e `data.sku = "SERV-001"` |
| Banco: `audit_record` (`entity_type = 'Product'`, `entity_id = serviceC`) | a última linha tem `rev_type = 2` (delete), `data` com `"sku": "SERV-001"` e a `audit_revision` com o `user_id` do owner e o `tenant_id` de A |
| `POST /products` com SKU `SERV-001` | `201` (o excluído saiu da tabela `products`) |
| `POST /products/{serviceC}/restore` | `409 restore_conflict` (campo `sku`) |
| `DELETE` do produto novo `SERV-001` → `POST /products/{serviceC}/restore` | `204` e `200`; o restaurado tem o **mesmo id** `serviceC`; `GET /products/{serviceC}/revisions` termina com `delete` seguido de `create` (a restauração); some de `GET /products/trash` |

### Passo 10 — Isolamento entre tenants

| Requisição | Esperado |
|------------|----------|
| signup de uma **segunda empresa** (outro CNPJ e e-mail) → token B | `201` |
| com token B: `GET /products/count` e `GET /products` | `0` e `X-Total-Count: 0` |
| com token B: `GET /products/{productA}`, `GET /products/{productA}/stock`, `GET /sales-orders/{venda1}` | `404` |
| com token B: `DELETE /products/{productA}` | `404`; produto A inalterado no tenant A |
| com token B: `PUT /products/{productA}` | `201`: os ids são por schema (`02-api.md` §6.1), e B ganha outro produto com o mesmo id; produto A inalterado |
| com token B: `POST /sales-orders` usando `productA` | `422 invalid_reference` |
| com token B: `GET /products/lookup?code=<EAN-13 do A>` | `404` |
| com token B: `GET /products/trash`, `GET /products/{serviceC}/revisions`, `POST /products/{serviceC}/restore` | lixeira vazia, `404`, `404` (o `audit_record` de A fica no schema de A) |
| com token B: todos os relatórios do catálogo, no período das vendas de A | nenhuma linha de A; `cash-session` e `inventory-count-sheet` com ids de A → `404` |
| com token B: primeira venda concluída | `code = "PV-000001"`: a numeração é por empresa |
| Banco: `SELECT count(*) FROM t_<cnpj de A>.product WHERE id IN (<productA>, <productB>)` | `2`; o schema de B não tem nenhum dos dois além do criado pelo `PUT` |

### Passo 11 — Signout

| Requisição | Esperado |
|------------|----------|
| `POST /auth/signout { refreshToken }` | `204` |
| `POST /auth/refresh` com o mesmo refresh | `401` |

## 5. Testes complementares (também automatizados)

### 5.1 Concorrência (`stock.rs`, `sales.rs`)

- Produto com saldo 1. Disparar **2 vendas PDV simultâneas** de 1 unidade (um `tokio::task::JoinSet` com as duas requisições). Esperado: exatamente uma `201` e uma `409 insufficient_stock`; saldo final `0.0000`; 1 movimento `sale`.
- 2 recebimentos de compra confirmados em paralelo para o mesmo produto: saldo e custo médio finais iguais ao cálculo sequencial.
- 20 vendas paralelas: números de documento únicos e sequenciais (`PV-000001` … `PV-000020`, sem buracos nem repetição).

### 5.2 Isolamento sistemático (`tenancy.rs`)

Implementado (`tests/api/tenancy.rs`, contra as duas APIs): o signup cria o schema `t_<cnpj>` na última versão e `public` não tem tabela de empresa; o banco recusa uma referência a uma linha de outra empresa (o SQL roda no schema de B, `Api::in_company`); leitura, `PUT` e `DELETE` de B sobre um registro de A (`404`, `201` com outro registro, `404`), listas de B sem os registros de A e chaves únicas por empresa. Os relatórios de B sem os dados de A ficam em `reports.rs` (`a_company_sees_only_its_data`).

**Previsto:** gerar os casos a partir da lista de rotas do OpenAPI: para **cada** rota `GET/PUT/DELETE /{recurso}/{id}` e `GET /{recurso}/{id}/revisions`, `POST /{recurso}/{id}/restore`, cria o recurso no tenant A e chama com o token do tenant B, esperando `404`; e `GET /{recurso}`, `/count` e `/trash` com o token B não retornam registros do A. Uma rota nova sem cobertura faz o teste falhar (a lista de exceções é explícita).

### 5.3 Convite e permissões (jornada curta)

1. Owner chama `POST /users/invitations { email, roleIds: [seller] }`.
2. O teste lê o token do convite em `email_outbox` (`api.mailed_token`).
3. `POST /auth/invitations/{token}/accept { name, password }` → tokens do vendedor.
4. Vendedor: `GET /products/{productA}` sem `costPrice`/`averageCost`; venda PDV `201`; `POST /stock/adjustments` → `403`; `GET /users` → `403`.

### 5.4 Recuperação de senha

`POST /auth/recover-password` → token lido do outbox → `POST /auth/reset-password` → signin com a senha nova `200`, com a antiga `401`, e refresh tokens anteriores revogados.

### 5.5 Rate limit

Não é testado pela API: o rate limit fica na CDN ([02-api.md §8.3](02-api.md#83-rate-limit-na-cdn)), fora do processo testado. As regras são conferidas na configuração da CDN.

## 6. Exemplo — teste de jornada

Esboço de um passo do `journey.rs` previsto (§3), com os helpers de `tests/support`:

```rust
use serde_json::json;

use crate::support::*;

#[tokio::test]
async fn receiving_with_freight_updates_the_average_cost() {
    let api = Api::start().await;
    let owner = api.signup("Loja Jornada").await;
    let o = Some(&owner);
    let store = api.store(&owner).await;
    let unit = api.unit_id(&owner, "UN").await;
    let product = |sku: &str| json!({"sku": sku, "name": format!("Produto {sku}"), "unitId": unit, "salePrice": "20"});
    let a = api.create(&owner, "/v1/products", product("A")).await;
    let b = api.create(&owner, "/v1/products", product("B")).await;
    let supplier = api
        .create(&owner, "/v1/partners", json!({"personType": "company", "document": numeric_cnpj(), "name": "Fornecedor", "isSupplier": true}))
        .await;

    let order = api
        .create(&owner, "/v1/purchase-orders", json!({
            "supplierId": supplier, "storeId": store, "freightAmount": "10.00",
            "items": [{"productId": a, "quantity": "10", "unitCost": "10.00"},
                      {"productId": b, "quantity": "5", "unitCost": "40.00"}],
        }))
        .await;
    api.post(&format!("/v1/purchase-orders/{order}/send"), json!({}), o).await.expect(200);
    let receipt = s(&api.post(&format!("/v1/purchase-orders/{order}/receive"), json!({}), o).await.expect(201), "id");
    api.post(&format!("/v1/purchase-receipts/{receipt}/confirm"), json!({"invoiceNumber": "1234", "invoiceDate": "2026-10-20"}), o)
        .await
        .expect(200);

    let stock = api.get(&format!("/v1/products/{a}/stock"), o).await.expect(200);
    assert_eq!(s(&stock, "[0].quantity"), "10.0000");
    assert_eq!(s(&stock, "[0].averageCost"), "10.3330");
}
```

`expect(status)` confere o status e devolve o JSON; `problem(status, code)` confere também o `application/problem+json`, o `code` e o `requestId` igual ao header `X-Request-Id`; `invalid(campo)` confere o `422 validation_error` com o campo em `errors`. Valores decimais são comparados como string (`s(&json, "caminho")`).

## 7. Execução

| Comando | O que faz |
|---------|-----------|
| `go test ./...` (em `api/`) | os testes da API Go: schemas, retenção, contrato OpenAPI, expiração de orçamentos, relatórios, empresa de demonstração (PostgreSQL embarcado; não exige Docker) |
| `go build -o ~/bin/decisao-go ./cmd/decisao` (em `api/`) e `API_BIN=$HOME/bin/decisao-go cargo test --test api` (em `backend/`) | os testes de integração desta seção contra a API Go |

Na API Rust arquivada (em `backend/`):

| Comando | O que faz |
|---------|-----------|
| `cargo test` | todos os testes, unitários e de integração (sobe o PostgreSQL embarcado; não exige Docker) |
| `cargo test --test api tenancy` | só os testes de integração cujo nome contém `tenancy` (o módulo ou o teste) |
| `cargo test --lib` | só os unitários |
| `TEST_DATABASE_ADMIN_URL="postgres://postgres:postgres@localhost:5432/postgres" cargo test` | usa um PostgreSQL existente em vez do embarcado |
| `RUST_LOG=debug cargo test <nome> -- --nocapture` | com os logs da API |

Os binários do PostgreSQL embarcado são Linux (`linux-amd64` ou `linux-arm64v8`): em Windows ou macOS, use `TEST_DATABASE_ADMIN_URL` (por exemplo, o PostgreSQL do `docker-compose.yml`) ou rode os testes no WSL ou num container.

## 8. CI (GitHub Actions)

`.github/workflows/api.yml` (o job de imagem com teste de fumaça e os testes de contrato da API Rust no CI são **previstos**):

| Job | Gatilho | Passos |
|-----|---------|--------|
| `api` | push na `main`, PR que altera `api/**` e execução manual | `gofmt -l`, `go vet ./...`, `go test ./...` (cache dos módulos pelo `setup-go` e dos binários do PostgreSQL embarcado) e o build da imagem `linux/arm64`, com push no Docker Hub (`<DOCKER_USER>/api:latest` e `:<sha>`) só a partir da `main` |
| `api-image` (previsto) | push e PR que alteram `api/**`, depois de `api` | sobe a imagem com PostgreSQL, RustFS e Mailpit e roda um teste de fumaça (`/health/ready`, signup, upload de imagem, PDF de relatório, e-mail no Mailpit) |

- O merge em `main` exige os jobs verdes.
- Tempo alvo: `api` < 5 min com o cache quente, teste de fumaça < 5 min.
- Testes instáveis (flaky) não podem ser ignorados com retry automático: devem ser corrigidos ou marcados com issue aberta e prazo.

## 9. Critérios de aceite dos testes

- [ ] A jornada da §4 roda do banco vazio até o passo 11 sem intervenção manual (`cargo test`).
- [ ] Todos os valores esperados da §4 são verificados como string exata.
- [ ] Os testes de concorrência (§5.1) e isolamento (§5.2) passam em 10 execuções seguidas.
- [ ] O CI bloqueia o merge quando qualquer passo falha e publica os relatórios.
- [ ] Qualquer mudança em regra de estoque, custo, totais ou financeiro que altere um valor da §4 exige atualizar este documento no mesmo PR.

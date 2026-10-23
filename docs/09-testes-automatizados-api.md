# 09 — Testes automatizados da API (jornada completa)

## 1. Objetivo

Garantir, a cada push e pull request, que a API funciona de ponta a ponta no fluxo principal do negócio:

**signup → signin → cadastro de produtos → compra (entrada no estoque) → venda (saída do estoque) → conferência do estoque**

O teste roda sem intervenção manual, a partir de um banco vazio, e falha se qualquer status HTTP, saldo, custo, total ou lançamento divergir dos valores esperados da §4.

Complementa os testes unitários e de integração por recurso descritos em [02-api.md §14](02-api.md#14-testes-da-api).

## 2. Duas execuções das mesmas classes

| Execução | Ferramenta | Onde roda | O que garante |
|----------|-----------|-----------|---------------|
| **A — JVM** | `@QuarkusTest` + RestAssured, com Dev Services (PostgreSQL 18 em Testcontainers), `MemoryStorage` ou S3 de teste e mailer mock | `./mvnw verify` (local e CI) | Regras de negócio e valores exatos, com acesso ao banco e ao storage para asserções internas (chave do objeto no bucket, `revinfo`, tabelas `_aud`) e relógio controlado |
| **B — Binário nativo** | `@QuarkusIntegrationTest` (subclasses das classes da camada A) contra o executável nativo, com Dev Services, RustFS/MinIO e Mailpit em Testcontainers | `./mvnw verify -Dnative` (local e job `api-native` no CI) | O executável nativo, os changesets Liquibase, a configuração por variáveis de ambiente, CORS, compressão, S3 e o envio de e-mail (via Mailpit) funcionam como em produção |

As duas execuções rodam **a mesma jornada** (§4) com os mesmos valores esperados, porque a classe nativa só estende a da JVM (`class JourneyIT extends JourneyTest {}`). Asserções que dependem de estar no mesmo processo da API (injeção de beans, relógio controlado, mailer mock) ficam em métodos marcados `@DisabledOnIntegrationTest`, com alternativa pela API ou pelo banco quando existir.

## 3. Estrutura e infraestrutura de teste

```
backend/src/test/
├── java/br/com/erp/
│   ├── support/
│   │   ├── ApiClient.java          # RestAssured com token, refresh, gzip e OpenApiValidationFilter (get/post/put/delete/upload)
│   │   ├── TestData.java           # gerador de CNPJ/CPF/EAN-13 válidos, e-mails únicos
│   │   ├── Asserts.java            # assertMoney("175.10", v), assertQty(...), assertProblem(resp, 409, "insufficient_stock")
│   │   ├── Db.java                 # JDBC como erp_owner, só para asserções internas
│   │   ├── Mailbox.java            # token do e-mail: email_outbox (JVM) ou API do Mailpit (nativo)
│   │   ├── FixedClockProfile.java  # QuarkusTestProfile: relógio fixo, limites de rate limit altos
│   │   └── MailpitResource.java    # QuarkusTestResourceLifecycleManager: Mailpit e RustFS em Testcontainers
│   ├── JourneyTest.java            # jornada completa da §4 (@TestMethodOrder, passos numerados)
│   ├── ConcurrencyTest.java        # §5.1
│   ├── IsolationTest.java          # §5.2
│   ├── InviteAndPermissionsTest.java  # §5.3
│   ├── PasswordRecoveryTest.java   # §5.4
│   ├── RateLimitTest.java          # §5.5
│   └── it/
│       ├── JourneyIT.java          # extends JourneyTest — roda contra o binário nativo
│       ├── IsolationIT.java
│       ├── InviteAndPermissionsIT.java
│       └── RateLimitIT.java        # só o cenário auth_strict (§5.5)
└── resources/
    ├── application.properties      # perfil %test
    └── fixtures/                   # imagens PNG/JPEG de teste
```

### 3.1 Infraestrutura (camada A)

```properties
%test.quarkus.datasource.devservices.image-name=postgres:18
%test.quarkus.datasource.devservices.username=erp_owner     # Liquibase roda como dono
%test.quarkus.datasource.devservices.init-script-path=db/test-init.sql   # cria erp_app
%test.quarkus.liquibase.migrate-at-start=true
%test.storage.backend=memory
%test.quarkus.mailer.mock=true
%test.jobs.enabled=false
```

Regras:
- **Isolamento entre testes:** cada classe cria os próprios tenants (signup com CNPJ e e-mail únicos), então os testes não dependem de ordem entre classes nem de banco limpo. Dentro de `JourneyTest`, os passos são ordenados e compartilham estado.
- A API do teste conecta como `erp_app` (sem DDL), igual a produção; o Liquibase roda como `erp_owner`.
- **Relógio:** a API usa um `java.time.Clock` produzido por CDI; o `FixedClockProfile` fixa a data em `2026-10-20T12:00:00-03:00`, para que vencimentos sejam determinísticos. No binário nativo, o mesmo instante é passado por configuração (`erp.clock.fixed=2026-10-20T15:00:00Z`, só aceito fora do perfil `prod`).
- O CI roda a camada A com o S3 de teste (RustFS em Testcontainers) para validar a integração S3; localmente, `MemoryStorage` é o padrão.
- Toda requisição e resposta do `ApiClient` passa pelo `OpenApiValidationFilter` contra o contrato servido pela própria API ([02-api.md §15.7](02-api.md#157-testes-do-contrato)); resposta fora do contrato falha o passo.
- Nenhum `Thread.sleep`: o envio de e-mail é verificado lendo `email_outbox` (ou o Mailpit, na camada B, com espera ativa limitada via Awaitility).
- Rate limit: a jornada (§4) faz várias chamadas de auth do mesmo IP em poucos segundos e estouraria a faixa `auth_strict`. Por isso, os testes da §4 e da §5.1–5.4 sobem a API com limites altos (`RATE_LIMIT_*=10000/min`) e o rate limit **ligado**. O comportamento do limite é testado na §5.5, com os valores padrão e o `TimeMeter` do Bucket4j controlado pelo teste, sem esperar o tempo real.

### 3.2 Dados de teste

- CNPJ do tenant: gerado com dígitos verificadores válidos, **alfanumérico** em uma das execuções (ex.: `12ABC34501DE35`) e numérico em outra (matriz do CI), para cobrir os dois formatos.
- E-mails: `owner+<uuid>@e2e.test`.
- Código de barras: EAN-13 válido gerado pelo helper.
- Senha: `Senha@E2e2026` (inclui caractere especial, que a API deve aceitar).
- Nunca usar CNPJ/CPF de pessoas ou empresas reais.

## 4. Jornada principal

Valores monetários e quantidades são comparados como **string decimal exata** (`"175.10"`, `"11.1665"`). Cada passo registra o `requestId` da resposta no log do teste para facilitar o diagnóstico.

### Passo 0 — Saúde

| Requisição | Esperado |
|------------|----------|
| `GET /health/live` | `200` |
| `GET /health/ready` | `200` (banco e storage) |
| `GET /api/v1/openapi?format=json` | `200`, `openapi = "3.1.0"`, contém `components.securitySchemes.bearerAuth` |
| `GET /api/v1/docs` | `200`, `Content-Type: text/html` (Swagger UI, inclusive no binário nativo) |
| `GET /api/v1/enums` com `Accept-Encoding: gzip` | `200`, `Content-Encoding: gzip`, `X-API-Version: 1` |
| `OPTIONS /api/v1/products` com `Origin: <WEB_URL>` | `Access-Control-Allow-Origin: <WEB_URL>`; com `Origin: https://evil.test` → sem o header |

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
| `POST /products` com SKU `CABO-001` repetido | `409 duplicate` (campo `sku`) |
| `PUT /products/{productA}/image` | `200`; objeto existe no storage com a chave de `imagePath` |
| `GET /products/lookup?code=<EAN-13>` | `200`, `id = productA` |
| `GET /products/search?q=cabo` | array com 1 item; `X-Total-Count: 1` |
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
| `PUT /products/{productA}` (registro completo com `minStock: "20"` e a `version` atual) → `GET /reports/low-stock` | contém A |
| Banco: soma de `stock_movements` (entradas − saídas) por produto | igual a `stock_balances.quantity` (A 17, B 4) |
| `GET /financial-titles?kind=payable&status=open` | soma `"430.00"` (`310.00 + 120.00`) |

### Passo 9 — Revisões, versão, exclusão e restauração

| Requisição | Esperado |
|------------|----------|
| `PUT /products/{productA}` (registro completo com `salePrice: "31.90"` e `version: <atual>`) | `200`, `version` incrementada |
| repetir o `PUT` com a versão antiga | `409 version_conflict` |
| `GET /products/{productA}/revisions` | contém `create` e `update` com `changes.salePrice = { from: "29.90", to: "31.90" }` e `user.id` do owner |
| `DELETE /products/{productA}` | `409 cannot_delete` (tem saldo) |
| `DELETE /products/{serviceC}` | `204`; some de `GET /products`; aparece em `GET /products/trash` com `deletedBy.id` do owner |
| Banco: `products_aud` | linha com `revtype = 2` (DEL) para `serviceC`, com `sku = 'SERV-001'` preenchido (`store-data-at-delete`) e `revinfo.user_id` do owner |
| `POST /products` com SKU `SERV-001` | `201` (o excluído saiu da tabela `products`) |
| `POST /products/{serviceC}/restore` | `409 restore_conflict` (campo `sku`) |
| `DELETE` do produto novo `SERV-001` → `POST /products/{serviceC}/restore` | `204` e `200`; o restaurado tem o **mesmo id** `serviceC`; `GET /products/{serviceC}/revisions` contém `create`, `delete` e `restore`; some de `GET /products/trash` |

### Passo 10 — Isolamento entre tenants

| Requisição | Esperado |
|------------|----------|
| signup de uma **segunda empresa** (outro CNPJ e e-mail) → token B | `201` |
| com token B: `GET /products/count` e `GET /products/search` | `0` e `X-Total-Count: 0` |
| com token B: `GET /products/{productA}`, `GET /products/{productA}/stock`, `GET /sales-orders/{venda1}` | `404` |
| com token B: `PUT /products/{productA}` e `DELETE /products/{productA}` | `404`; produto A inalterado no tenant A |
| com token B: `POST /sales-orders` usando `productA` | `422 invalid_reference` |
| com token B: `GET /products/lookup?code=<EAN-13 do A>` | `404` |
| com token B: `GET /products/trash`, `GET /products/{serviceC}/revisions`, `POST /products/{serviceC}/restore`, `GET /audit-logs?recordId=<productA>` | lixeira vazia, `404`, `404`, lista vazia (revisões do Envers filtradas por tenant) |
| Banco: `SELECT DISTINCT tenant_id FROM products WHERE id IN (<productA>, <productB>)` | só o tenant A (o `@TenantId` gravou o tenant do token) |

### Passo 11 — Signout

| Requisição | Esperado |
|------------|----------|
| `POST /auth/signout { refreshToken }` | `204` |
| `POST /auth/refresh` com o mesmo refresh | `401` |

## 5. Testes complementares (também automatizados)

### 5.1 Concorrência (`ConcurrencyTest`)

- Produto com saldo 1. Disparar **2 vendas PDV simultâneas** de 1 unidade (`CompletableFuture` em um executor com 2 threads, liberadas juntas por um `CountDownLatch`). Esperado: exatamente uma `201` e uma `409 insufficient_stock`; saldo final `0.0000`; 1 movimento `sale`.
- 2 recebimentos de compra confirmados em paralelo para o mesmo produto: saldo e custo médio finais iguais ao cálculo sequencial.
- 20 vendas paralelas: números de documento únicos e sequenciais (`PV-000001` … `PV-000020`, sem buracos nem repetição).

### 5.2 Isolamento sistemático (`IsolationTest`)

Teste gerado a partir da lista de rotas do OpenAPI: para **cada** rota `GET/PUT/DELETE /{recurso}/{id}` e `GET /{recurso}/{id}/revisions`, `POST /{recurso}/{id}/restore`, cria o recurso no tenant A e chama com o token do tenant B, esperando `404`; e `GET /{recurso}`, `/count`, `/search` e `/trash` com o token B não retornam registros do A. Uma rota nova sem cobertura faz o teste falhar (a lista de exceções é explícita).

### 5.3 Convite e permissões (jornada curta)

1. Owner chama `POST /users/invitations { email, roleIds: [seller] }`.
2. O teste lê o token do convite em `email_outbox` (camada A) ou na API do Mailpit `GET /api/v1/messages` (camada B), via `Mailbox`.
3. `POST /auth/invitations/{token}/accept { name, password }` → tokens do vendedor.
4. Vendedor: `GET /products/{productA}` sem `costPrice`/`averageCost`; venda PDV `201`; `POST /stock/adjustments` → `403`; `GET /users` → `403`.

### 5.4 Recuperação de senha

`POST /auth/recover-password` → token lido do outbox/Mailpit → `POST /auth/reset-password` → signin com a senha nova `200`, com a antiga `401`, e refresh tokens anteriores revogados.

### 5.5 Rate limit por IP (`RateLimitTest`)

API com os limites padrão de [02-api.md §8.3](02-api.md#83-rate-limit-por-ip-e-por-usuário) (perfil de teste próprio) e `TimeMeter` controlado. O IP de cada requisição é definido pelo teste: a API do teste tem `quarkus.http.proxy.trusted-proxies=127.0.0.1` e o cliente envia `X-Forwarded-For`.

| Cenário | Esperado |
|---------|----------|
| 5 `POST /auth/signin` com senha errada do IP `203.0.113.10` | `401` nas 5; headers `RateLimit-Limit`, `RateLimit-Remaining` decrescendo |
| 6ª tentativa do mesmo IP | `429 rate_limited`, `scope = "auth_strict"`, `Retry-After` > 0, headers de CORS presentes quando há `Origin` permitido |
| mesma tentativa do IP `203.0.113.11` | `401` (outro IP, outro contador) |
| avançar o relógio pelo `Retry-After` e tentar de novo do `203.0.113.10` | `401` (liberado) |
| 4 `POST /auth/recover-password` para o mesmo e-mail, alternando 4 IPs | a 4ª retorna `429`, `scope = "auth_identity"` (limite por e-mail) |
| IPv6 `2001:db8:1:1::1` e `2001:db8:1:1::2` (mesmo `/64`) | compartilham o contador; `2001:db8:1:2::1` não |
| `X-Forwarded-For: 1.2.3.4` enviado **sem** passar por proxy confiável (API com `TRUSTED_PROXIES` vazio) | header ignorado; o contador usado é o do IP da conexão |
| 601 `GET /products` do mesmo usuário com IPs diferentes | a 601ª (depois do burst) retorna `429`, `scope = "user_global"` |
| 2 usuários diferentes, mesmo IP, 500 `GET` cada | todos `200` (o `ip_global` comporta CGNAT) |
| `GET /health` 2.000 vezes do mesmo IP | todos `200` (isento) |
| IP em `RATE_LIMIT_ALLOWLIST` excede `auth_strict` | não recebe `429` |
| após um `429`, a resposta | não altera dados (nenhuma linha nova em `revinfo` nem em `refresh_tokens`) |

Na camada B, `RateLimitIT` roda contra o binário nativo com os limites padrão (sem relógio controlado) e verifica só o cenário de `auth_strict` (6 signins errados → `429` com `Retry-After`), num CNPJ e e-mail próprios.

## 6. Exemplo — jornada (camada A, reaproveitada na B)

```java
@QuarkusTest
@TestProfile(FixedClockProfile.class)
@TestMethodOrder(MethodOrderer.OrderAnnotation.class)
class JourneyTest {

    static ApiClient owner;
    static String productA, productB, warehouseId;

    @Test @Order(1)
    void signup() {
        var signup = ApiClient.anonymous().post("/auth/signup", Fixtures.signup())
            .then().statusCode(201)
            .body("roles", contains("owner"))
            .extract().as(AuthResponse.class);
        owner = ApiClient.withToken(signup.accessToken());

        warehouseId = owner.get("/warehouses").then().statusCode(200)
            .body("[0].isDefault", is(true))
            .extract().path("[0].id");
    }

    @Test @Order(4)
    void purchaseWithFreight() {
        var po = owner.createPurchaseOrder(supplier, List.of(item(productA, "10", "10.00"), item(productB, "5", "40.00")), "10.00");
        owner.post("/purchase-orders/" + po + "/send").then().statusCode(200);
        var receipt = owner.post("/purchase-orders/" + po + "/receive").then().statusCode(201).extract().<String>path("id");
        owner.post("/purchase-receipts/" + receipt + "/confirm", Map.of("invoiceNumber", "1234", "invoiceDate", "2026-10-20"))
            .then().statusCode(200);

        var stock = owner.stockOf(productA);
        assertQty("10.0000", stock.quantity());
        assertMoney("10.3330", stock.averageCost());
    }

    // ... passos 0 a 11 conforme a §4
}
```

```java
@QuarkusIntegrationTest
@QuarkusTestResource(MailpitResource.class)
class JourneyIT extends JourneyTest { }   // a mesma jornada contra o executável nativo
```

## 7. Execução

| Comando | O que faz |
|---------|-----------|
| `./mvnw verify` | unitários, integração e camada A (exige Docker para os Dev Services) |
| `./mvnw verify -Dtest=JourneyTest` | só a jornada, na JVM |
| `./mvnw verify -Dnative -Dquarkus.native.container-build=true` | gera o binário nativo e roda a camada B (`*IT`) contra ele |

## 8. CI (GitHub Actions)

| Job | Gatilho | Passos |
|-----|---------|--------|
| `api-test` | push e PR que alteram `backend/**` | Spotless check, compilação com `-Werror`, `./mvnw verify` (unitários + integração + camada A + `OpenApiContractTest`), JaCoCo, checagem do contrato exportado (`git diff --exit-code backend/openapi/`), com matriz `cnpj: [numeric, alphanumeric]` |
| `api-native` | push e PR que alteram `backend/**`, depois de `api-test` | build nativo em container (Mandrel para Java 25) e camada B; publica os relatórios do Surefire/Failsafe como artefatos; em caso de falha, anexa o log do executável |

- O merge em `main` exige os dois jobs verdes.
- Tempo alvo: `api-test` < 5 min, `api-native` < 15 min (com cache do Maven).
- Testes instáveis (flaky) não podem ser ignorados com retry automático: devem ser corrigidos ou marcados com issue aberta e prazo.

## 9. Critérios de aceite dos testes

- [ ] A jornada da §4 roda do banco vazio até o passo 11 sem intervenção manual, na JVM (camada A) e no binário nativo (camada B).
- [ ] Todos os valores esperados da §4 são verificados como string exata.
- [ ] Os testes de concorrência (§5.1), isolamento (§5.2) e rate limit (§5.5) passam em 10 execuções seguidas.
- [ ] O CI bloqueia o merge quando qualquer passo falha e publica os relatórios.
- [ ] Qualquer mudança em regra de estoque, custo, totais ou financeiro que altere um valor da §4 exige atualizar este documento no mesmo PR.

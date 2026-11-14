# 09 — Testes automatizados da API (jornada completa)

## 1. Objetivo

Garantir, a cada push e pull request, que a API funciona de ponta a ponta no fluxo principal do negócio:

**signup → signin → cadastro de produtos → compra (entrada no estoque) → venda (saída do estoque) → conferência do estoque**

O teste roda sem intervenção manual, a partir de um banco vazio, e falha se qualquer status HTTP, saldo, custo, total ou lançamento divergir dos valores esperados da §4.

Complementa os testes unitários e de integração por recurso descritos em [02-api.md §14](02-api.md#14-testes-da-api).

> **Estado.** Os testes de integração por HTTP estão em `api/internal/e2e` (131 testes, 02 §14), portados da suíte da API Rust arquivada ([DEPRECATED.md](DEPRECATED.md)): cobrem cada recurso e regra que os passos da §4 usam, e a maior parte da §5. A jornada da §4 roda **num teste só**, em ordem e com os valores exatos daqui: `TestTheMainJourney` (`internal/e2e/journey_test.go`).

## 2. Uma execução: `go test ./...`

| Ferramenta | Onde roda | O que garante |
|-----------|-----------|---------------|
| `go test ./...` em `api/` (local e CI): um `TestMain` por pacote sobe um PostgreSQL 18 embarcado, monta a API com `server.Build` e `server.Fiber` e a chama pelo roteador real (`httptest.NewRequest`, em `tenancy`) ou num servidor HTTP local (`httptest.NewServer`, em `e2e` e no `seed-demo`) | `api/` | Regras de negócio e valores exatos, com acesso ao banco para asserções internas (`audit_record`, `email_outbox` e linhas de cada empresa) |

Os testes exercitam o mesmo código do binário de produção. A **imagem** tem o seu teste de fumaça (`internal/smoke`, build tag `smoke`): o CI a sobe com PostgreSQL, RustFS e Mailpit (`docker-compose.smoke.yml`) e a chama por HTTP antes de publicá-la (§8).

## 3. Estrutura e infraestrutura de teste

```
api/internal/
├── testpg/testpg.go          # o PostgreSQL embarcado de uma execução (porta livre, cache, nova tentativa)
├── testguard/testguard.go    # os comandos sem filtro de tenant_id vistos na execução (core.TenantGuard)
├── testcontract/             # cada resposta do e2e conferida contra o OpenAPI (02 §15.1)
├── e2e/support_test.go       # TestMain (PostgreSQL embarcado, papel sem superusuário), start(t), stubs, helpers de JSON
├── smoke/smoke_test.go       # só com -tags smoke: a imagem, contra o docker-compose.smoke.yml (§8)
├── e2e/journey_test.go       # a jornada da §4, passo a passo, num teste só
├── e2e/*_test.go             # auth, membership, problem, catalog, registers, partners, products, stock,
│                             # purchases, sales, finance, service_orders, reports, mail, tenancy, docs, util
├── tenancy/tenancy_test.go   # TestMain (PostgreSQL embarcado, API), signup, catálogo, busca, retenção, orçamentos
├── tenancy/contract_test.go  # OpenAPI: toda rota servida documentada e vice-versa (§5.2)
├── tenancy/demo_test.go      # seed-demo contra a API num servidor local
├── core/*_test.go            # JSON, página do 404 e problem+json
├── reports/reports_test.go   # formatação, WinAnsi e cada relatório renderizado
├── sales/print_test.go       # valor por extenso
├── server/listen_test.go     # HTTPS e texto puro (HTTP/1.1) e releitura do certificado
└── demo/demo_test.go         # opções do seed-demo
```

A jornada da §4 é `TestTheMainJourney` (`go test ./internal/e2e -run TestTheMainJourney -v` mostra cada passo no log); cada recurso que ela usa também tem os seus testes em `internal/e2e`.

### 3.1 Infraestrutura

O `TestMain` de `internal/e2e` sobe o PostgreSQL embarcado (`internal/testpg`; ou usa o de `TEST_DATABASE_ADMIN_URL`), cria um papel sem superusuário e um database dele, como em produção, e aplica as migrations como a API ao subir; cada teste chama `start(t, chave, valor, ...)`, que monta as `Settings` abaixo (mais as sobrescritas do teste), um pool de 5 conexões, os stubs da BrasilAPI, ViaCEP e IBGE e a API num `httptest.NewServer`. As asserções internas usam um pool de superusuário (`query`, `scalar`, `exec`), em que `@tenant` é o id da empresa do teste. Os dois `TestMain` (`e2e` e `tenancy`) ligam a **guarda de `tenant_id`** (`core.TenantGuard`): todo comando que cita uma tabela de empresa sem o filtro é anotado, e a execução reprova se algum aparecer. O `TestMain` de `internal/e2e` também confere **cada resposta JSON contra o OpenAPI** (`internal/testcontract`, 02 §15.1) e reprova a execução se alguma não bater com o documento. O `TestMain` de `internal/tenancy` faz o mesmo sem o servidor HTTP:

```text
STORAGE_BACKEND=memory
MAIL_MOCK=true
JOBS_ENABLED=false
```

Regras:
- **Banco:** o `TestMain` sobe um PostgreSQL 18 dos binários do embedded-postgres (`~/.cache/embedded-postgres-go`, baixados na primeira execução) numa porta livre, num diretório temporário, e aplica as migrations (`server.Migrate`).
- **Isolamento entre testes:** cada teste cria as próprias empresas (signup com CNPJ e e-mail únicos), então os testes não dependem de ordem nem de banco limpo. Todas as empresas dividem as tabelas, e a guarda de `tenant_id` (§3.1) roda em todo teste, o que exercita o isolamento o tempo todo.
- **Relógio:** não há relógio fixo; a API usa o fuso de São Paulo (UTC−3), e os testes calculam as datas esperadas a partir de hoje. A jornada fixa só a data da nota fiscal (`2026-10-20`, que dá o vencimento `2026-11-19`); a curva ABC usa o dia de hoje. Um relógio injetável, para fixar `2026-10-20T12:00:00-03:00`, segue **previsto**.
- Nenhum `sleep` para esperar: o e-mail é verificado lendo `email_outbox`, e os jobs são chamados direto.
- Rate limit: não há na API (fica na CDN, §5.5), então os testes podem repetir chamadas de auth do mesmo IP sem limite.

### 3.2 Dados de teste

- CNPJ do tenant: gerado com dígitos verificadores válidos, **alfanumérico** por padrão (ex.: `12ABC34501DE35`) e numérico nos testes que cobrem o formato antigo.
- E-mails: `owner+<uuid>@e2e.test`.
- Código de barras: EAN-13 válido.
- Senha: `Senha@E2e2026` (inclui caractere especial, que a API deve aceitar).
- Nunca usar CNPJ/CPF de pessoas ou empresas reais.

## 4. Jornada principal

Implementada em `internal/e2e/journey_test.go` (`TestTheMainJourney`), com uma empresa nova a cada execução. Valores monetários e quantidades são comparados como **string decimal exata** (`"175.10"`, `"11.1665"`). Cada passo é uma linha no log do teste (`-v`), e um status inesperado mostra o `requestId` da resposta.

### Passo 0 — Saúde

| Requisição | Esperado |
|------------|----------|
| `GET /health/live` | `200` |
| `GET /health/ready` | `200` (só o banco; não há check do storage, 02 §13) |
| `GET /openapi/v1.json` | `200`, documento OpenAPI com as rotas `/v1/*` |
| `GET /docs` | `200`, `Content-Type: text/html` (Scalar UI) |
| `GET /openapi/v1.json` com `Accept-Encoding: gzip` | `200`, `Content-Encoding: gzip` (o `/v1/enums` pede token: sem ele, o `401` é pequeno demais para comprimir) |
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
| `GET /stores` | 1 loja `MATRIZ` (o `isHeadquarters` segue previsto, 02 §11) |
| `GET /warehouses` | 1 depósito `Principal`, `isDefault = true` — guardar `warehouseId` |
| `GET /units?code=UN` | 1 unidade — guardar `unitId` |
| `GET /payment-methods` | contém `Dinheiro` (`cash`) e `PIX` (`pix`) — guardar os ids |
| `GET /payment-terms` | contém `30 dias` — guardar `paymentTermId` |
| `GET /financial-accounts` | contém `Caixa da loja` (`cash`) |
| Banco: `uuid_extract_version(id)` do `custom_user` do owner e das lojas | todos `7` (o id da empresa é o CNPJ) |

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
| `PUT /product-categories/{categoryId}/image` (PNG 800×600 sem transparência) | `200`; `imageUrl` com a chave `<tenantId>/categories/<categoryId>/<uuid>.jpg` (`tenantId` = id da empresa; o `imagePath` não sai na resposta). O storage dos testes é a memória, então a URL não é baixada |
| `POST /brands` `{ name: "Genérica" }` | `201` |
| `POST /products` A: `{ sku: "CABO-001", name: "Cabo USB-C", barcode: <EAN-13>, unitId, categoryId, salePrice: "29.90", controlsStock: true }` | `201` — `productA` |
| `POST /products` B: `{ sku: "CARR-001", name: "Carregador 20W", unitId, categoryId, salePrice: "89.90" }` | `201` — `productB` |
| `POST /products` C: `{ kind: "service", sku: "SERV-001", name: "Instalação", unitId, salePrice: "50.00", controlsStock: false }` | `201` — `serviceC` |
| `POST /products` com SKU `CABO-001` repetido | `409` sem corpo (violação de unicidade, `02-api.md` §8.2) |
| `PUT /products/{productA}/image` | `200`, com `imageUrl` |
| `GET /products/lookup?code=<EAN-13>` | `200`, `id = productA` |
| `GET /products?name:contains=cabo` | array com 1 item; `X-Total-Count: 1` |
| `GET /products/{productA}/stock` | `[]`: a linha do depósito nasce com o primeiro movimento |

### Passo 4 — Compra e entrada no estoque

Fornecedor: `POST /partners { personType: "company", document: <CNPJ válido>, name: "Distribuidora Teste", isCustomer: false, isSupplier: true }` → `supplierId`.

**Compra 1** (com frete):

| Requisição | Esperado |
|------------|----------|
| `POST /purchase-orders` `{ supplierId, storeId, warehouseId, paymentTermId, freightAmount: "10.00", items: [A 10 × "10.00", B 5 × "40.00"] }` | `201`; `status = draft`; `subtotal = "300.00"`, `total = "310.00"`; `code = "PC-000001"` |
| `POST /purchase-orders/{id}/send` | `200`, `status = sent` |
| `POST /purchase-orders/{id}/receive` | `201`, recebimento em `draft` com os 2 itens e saldo a receber |
| `PUT /purchase-receipts/{id}` (o recebimento com `invoiceNumber: "1234"`, `invoiceDate: "2026-10-20"`) | `204` |
| `POST /purchase-receipts/{id}/confirm` | `200`, `status = confirmed` |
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
| `POST /sales-orders` (a venda 1 abaixo) com pagamento em dinheiro **sem** caixa aberto | `409 cash_session_required` |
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
| Antes dela, a mesma venda com os pagamentos somando `170.00` | `422 validation_error` em `payments`; estoque inalterado |

**Venda sem estoque suficiente:**

| Requisição | Esperado |
|------------|----------|
| venda PDV de A `quantity: "18"` | `409 insufficient_stock` listando `productA` (disponível `17.0000`) |
| `GET /products/{productA}/stock` | ainda `17.0000` (transação revertida) |
| `GET /stock/movements?productId=<productA>` | nenhum movimento novo |

**Reserva (orçamento → pedido confirmado):**

| Requisição | Esperado |
|------------|----------|
| `POST /sales-orders { status: "quote", items: [B 2 × "89.90"] }` | `201`, `status = quote`, `code = "PV-000002"` (orçamento e venda têm a mesma numeração) |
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
| `GET /cash-sessions/{id}/summary` | `cashSales = "75.10"` (venda 2 entrou e foi estornada), PIX `"100.00"` em `methods`, `expected = "175.10"` (`100.00 + 75.10`) |
| `POST /cash-sessions/{id}/close { closingAmountDeclared: "175.10" }` | `200`, `status = closed`, `difference = "0.00"` |

### Passo 8 — Conferência do estoque

| Requisição | Esperado |
|------------|----------|
| `GET /stock/balances?warehouseId=<principal>&nonZero=true` | 2 linhas: A `17.0000`, B `4.0000`; serviço C não aparece |
| `GET /products/{productA}/movements` (vem do mais novo; lido em ordem cronológica) | 5 movimentos: `purchase +10 → 10`, `purchase +10 → 20`, `sale −3 → 17`, `sale −1 → 16`, `sale_return +1 → 17` (`balanceAfter` em cada um) |
| `GET /products/{productB}/movements` | `purchase +5 → 5`, `sale −1 → 4` (a reserva não gera movimento) |
| `GET /reports/stock-valuation?warehouseId=<principal>` | A `"189.83"`, B `"165.34"`, total `"355.17"` |
| `GET /reports/stock-valuation?warehouseId=<principal>&format=pdf` | `200`, `Content-Type: application/pdf`, `Content-Disposition: attachment; filename="valorizacao-do-estoque-…pdf"`, corpo começa com `%PDF`; texto extraído (as strings dos content streams, juntas por linha) contém o nome fantasia, `R$ 189,83`, `R$ 165,34` e `R$ 355,17` |
| `GET /reports/abc-curve?dateFrom=<hoje>&dateTo=<hoje>&criterion=revenue` | A: `revenue = "89.70"`, `51.23%`, acumulado `51.23%`, classe `A`; B: `"85.40"`, `48.77%`, acumulado `100.00%`, classe `C`; serviço C não aparece (venda 2 cancelada não conta) |
| o mesmo com `format=pdf` | `200`, PDF cujo texto contém `Curva ABC`, `51,23%` e `100,00%` |
| `GET /reports/price-list?format=pdf` | `200`, PDF com `CABO-001` e `R$ 29,90`, **sem** coluna de custo (owner sem `withCost=true`) |
| `GET /reports/sales?dateFrom=2026-01-01&dateTo=2027-06-30` | `422 validation_error` em `dateTo` (período acima de 366 dias) |
| `GET /reports/low-stock` | `rows` vazio (estoque mínimo 0) |
| `PUT /products/{productA}` (registro completo com `minStock: "20"`, `204`) → `GET /reports/low-stock` | só A |
| Banco: soma de `stock_movements` (entradas − saídas) por produto | igual a `stock_balances.quantity` (A 17, B 4) |
| `GET /financial-titles?kind=payable&status=open` | soma `"430.00"` (`310.00 + 120.00`) |

### Passo 9 — Revisões, exclusão e restauração

| Requisição | Esperado |
|------------|----------|
| `PUT /products/{productA}` (registro completo com `salePrice: "31.90"`) | `204` |
| `GET /products/{productA}/revisions` | do mais antigo para o mais novo: `type = "create"` com `data.salePrice = "29.90"` e, por último, `type = "update"` com `data.salePrice = "31.90"`; `userId` do owner em ambos |
| `DELETE /products/{productA}` | `409` sem corpo: o saldo referencia o produto (violação de FK, 02 §8.2) |
| `DELETE /products/{serviceC}` | `204`; some de `GET /products`; aparece em `GET /products/trash` com `type = "delete"`, `userId` do owner e `data.sku = "SERV-001"` |
| Banco, com `tenant_id` = A: `audit_record` (`entity_type = 'Product'`, `entity_id = serviceC`) | a última linha tem `rev_type = 2` (delete), `data` com `"sku": "SERV-001"` e a `audit_revision` com o `user_id` do owner |
| `POST /products` com SKU `SERV-001` | `201` (o excluído saiu da tabela `products`) |
| `POST /products/{serviceC}/restore` | `409` sem corpo (o SKU é do produto novo) |
| `DELETE` do produto novo `SERV-001` → `POST /products/{serviceC}/restore` | `204` e `200`; o restaurado tem o **mesmo id** `serviceC`; `GET /products/{serviceC}/revisions` termina com `delete` seguido de `create` (a restauração); some de `GET /products/trash` |

### Passo 10 — Isolamento entre tenants

| Requisição | Esperado |
|------------|----------|
| signup de uma **segunda empresa** (outro CNPJ e e-mail) → token B | `201` |
| com token B: `GET /products/count` e `GET /products` | `0` e `X-Total-Count: 0` |
| com token B: `GET /products/{productA}`, `GET /products/{productA}/stock`, `GET /sales-orders/{venda1}` | `404` |
| com token B: `DELETE /products/{productA}` | `404`; produto A inalterado no tenant A |
| com token B: `PUT /products/{productA}` | `201`: os ids são por empresa (`02-api.md` §6.1), e B ganha outro produto com o mesmo id; produto A inalterado |
| com token B: `POST /sales-orders` usando `productB` (o `productA` B acabou de criar pelo `PUT`) | `422 validation_error` em `items[0].productId` |
| com token B: `GET /products/lookup?code=<EAN-13 do A>` | `404` |
| com token B: `GET /products/trash`, `GET /products/{serviceC}/revisions`, `POST /products/{serviceC}/restore` | lixeira vazia, `404`, `404` (o `audit_record` de A tem o `tenant_id` de A) |
| com token B: todos os relatórios do catálogo (com os parâmetros obrigatórios no dia das vendas de A) | nenhuma linha de A; `cash-session` com a sessão de A → `404` |
| com token B: entrada de 1 unidade do produto do `PUT` e a primeira venda concluída | `code = "PV-000001"`: a numeração é por empresa |
| Banco, com `tenant_id` = A: `SELECT count(*) FROM product WHERE id IN (<productA>, <productB>)` | `2`; com o de B, só o criado pelo `PUT` |

### Passo 11 — Signout

| Requisição | Esperado |
|------------|----------|
| `POST /auth/signout { refreshToken }` | `204` |
| `POST /auth/refresh` com o mesmo refresh | `401` |

## 5. Testes complementares

### 5.1 Concorrência

- Implementado (`e2e/stock_test.go`): saldo 10 e **20 saídas simultâneas** de 1 unidade. Esperado: exatamente dez `201` e dez `409 insufficient_stock`; saldo final `0.0000`.
- Implementado (`e2e/sales_test.go`): **20 vendas paralelas**, acima das vagas de escrita da empresa: todas `201`, com números únicos e sequenciais (1 … 20, sem buracos nem repetição) e o saldo zerado.
- Implementado (`e2e/purchases_test.go`, `TestParallelReceiptsKeepTheAverageCost`): em 5 rodadas, **2 recebimentos** do mesmo produto (10 × 10,00 e 30 × 14,00) confirmados ao mesmo tempo: os dois `200`; saldo `40.0000` e custo médio `13.0000` no saldo e no produto, iguais ao cálculo sequencial em qualquer ordem; e os 2 movimentos encadeados no histórico (o mais novo com `balanceAfter = 40.0000`, o mais antigo com o próprio `quantity`).

### 5.2 Isolamento sistemático

Implementado (`internal/tenancy`): o signup grava as linhas da empresa; sincronizar o catálogo de novo não muda nada; a busca e os orçamentos rodam em cada empresa; o contrato confere cada rota do OpenAPI. Em `internal/e2e/tenancy_test.go`: toda tabela de empresa tem `tenant_id` à frente da chave e a FK para `company`; um `insert` sem empresa falha; o banco recusa uma FK para a linha de outra empresa; e uma empresa não lê, não altera, não exclui nem restaura o registro de outra, o `PUT` com o id de outra empresa cria outro registro (`201`), ; os relatórios de um documento de outra empresa dão `404` (`reports_test.go`).

Implementado também o caso gerado pelas rotas do OpenAPI (`e2e/isolation_test.go`, `TestIsolationOfEveryRouteOfTheOpenAPI`). O teste lê o `/openapi/v1.json` servido, cria na empresa A um registro de cada recurso (`fixtures`: cadastros, documentos, títulos, parcelas, lançamentos, movimentos, caixa, imagem da galeria, membro, convite e sessão) e, com o token da empresa B:

1. chama **todo** `GET` sem parâmetro de caminho em `/v1` (listas, `/count`, `/trash`, árvores, saldos, movimentos, dashboard, catálogo de relatórios): nenhuma resposta tem um id de A;
2. chama **toda** rota com parâmetro de caminho (as ações, `revisions`, `restore`, `print`, `summary`, `stock`, `movements`, a galeria e as demais), com os ids de A e um corpo que passa na validação: todas respondem `404`, sem um id de A no corpo (145 chamadas hoje);
3. por último, o `PUT /{recurso}/{id}` de cada cadastro, com o próprio registro de A como corpo: `201` quando o corpo não cita outro registro de A (B ganha um registro seu com o mesmo id) ou `422` quando cita (B não acha a referência);
4. confere que cada registro de A, lido com o token de A, está igual ao de antes.

Uma rota com parâmetro de caminho sem registro de A em `fixtures` e fora de `notTenantScoped` (convite por token, catálogo de relatórios, consultas de CEP e CNPJ) faz o teste falhar: uma rota nova entra coberta ou com a exceção explícita.

### 5.3 Convite e permissões (implementado em `e2e/membership_test.go` e `e2e/products_test.go`)

1. Owner chama `POST /users/invitations { email, roleIds: [seller] }`.
2. O teste lê o token do convite em `email_outbox`.
3. `POST /auth/invitations/{token}/accept { name, password }` → tokens do vendedor.
4. Vendedor: `GET /products/{productA}` sem `costPrice`/`averageCost`; venda PDV `201`; `POST /stock/adjustments` → `403`; `GET /users` → `403`.

### 5.4 Recuperação de senha (implementado em `e2e/auth_test.go`)

`POST /auth/recover-password` → token lido do outbox → `POST /auth/reset-password` → signin com a senha nova `200`, com a antiga `401`, e refresh tokens anteriores revogados.

### 5.5 Rate limit

Não é testado pela API: o rate limit fica na CDN ([02-api.md §8.3](02-api.md#83-rate-limit-na-cdn)), fora do processo testado. As regras são conferidas na configuração da CDN.

## 6. Exemplo — passo da jornada

O passo 4 em `internal/e2e/journey_test.go` (`api` sobe a API num servidor HTTP com `start(t)`; `create`, `action` e `Expect` fazem a requisição e conferem o status; `s` lê um campo da resposta como texto):

```go
order1 := order(A{
	M{"productId": productA, "quantity": "10", "unitCost": "10.00"},
	M{"productId": productB, "quantity": "5", "unitCost": "40.00"}}, "10.00")
eq(t, s(t, order1, "subtotal"), "300.00")
eq(t, s(t, order1, "total"), "310.00")
eq(t, s(t, order1, "code"), "PC-000001")
receiptID := receive(s(t, order1, "id")) // send → receive → nota no recebimento → confirm
a := stockOf(t, api, o, productA)
eq(t, s(t, a, "quantity"), "10.0000")
eq(t, s(t, a, "averageCost"), "10.3330")
```

Valores decimais são comparados como string exata.

## 7. Execução

| Comando (em `api/`) | O que faz |
|---------|-----------|
| `go test ./...` | todos os testes (sobe o PostgreSQL embarcado; não exige Docker) |
| `go test ./internal/tenancy -run Search` | só os testes cujo nome contém `Search` |
| `go vet ./...` e `gofmt -l .` | as checagens do CI |
| `docker compose -f docker-compose.smoke.yml up -d` e `go test -tags smoke -count=1 ./internal/smoke` | o teste de fumaça contra uma imagem (`SMOKE_IMAGE`), com as chaves JWT em `.smoke/jwt` (os comandos estão no cabeçalho do compose); depois, `docker compose -f docker-compose.smoke.yml down -v` |

Os binários do PostgreSQL embarcado existem para Linux, macOS e Windows (`internal/testpg`): os testes rodam nativos nos três, sem WSL nem Docker. O `initdb` recusa rodar como root: num container como root, rode `go test` com outro usuário.

## 8. CI (GitHub Actions)

`.github/workflows/api.yml`, dois jobs no runner self-hosted (ARM64, como o servidor):

| Job | Gatilho | Passos |
|-----|---------|--------|
| `api` | push na `main`, PR que altera `api/**` e execução manual | `gofmt -l`, `go vet ./...` e `go test ./...` (cache dos módulos pelo `setup-go` e dos binários do PostgreSQL embarcado) |
| `api-image` | os mesmos, depois de `api` | constrói a imagem `linux/arm64` no Docker local (cache do registry), gera chaves JWT descartáveis, sobe `docker-compose.smoke.yml` (projeto `decisao-smoke`, só no loopback, portas 18080, 19000 e 18025, sem volumes nomeados) e roda o teste de fumaça; com falha, publica os logs do compose; sempre derruba o stack e apaga a imagem local. Só a partir da `main`, e só com o teste de fumaça verde, publica no Docker Hub (`<DOCKER_USER>/api:latest` e `:<sha>`) |

O teste de fumaça (`internal/smoke/smoke_test.go`) espera até 2 minutos pelo `/health/ready` (a primeira subida migra o banco vazio, como o papel `decisao`, sem superusuário) e confere, pela imagem:

| Verificação | Esperado |
|-------------|----------|
| `GET /health/ready` | `200`, banco `UP` |
| `GET /v1/enums` por `127.0.0.1` (`API_DOMAIN=localhost`) | `403 forbidden_host` |
| `GET /openapi/v1.json` com `Accept-Encoding: gzip` | `Content-Encoding: gzip` |
| `POST /v1/auth/signup` | `201` (o banco migrado pela API ao subir) |
| `PUT /v1/product-categories/{id}/image` (PNG opaco) → `GET imageUrl` | a imagem no RustFS, lida pela URL pública, é um JPEG |
| `GET /v1/reports/price-list?format=pdf` | `200`, `application/pdf`, corpo `%PDF-` |
| Mailpit: `GET /api/v1/search?query=to:<e-mail>` | em até 60 s, o e-mail de boas-vindas da empresa, enviado pelo job do outbox por SMTP |

O runner precisa do Docker com o plugin `compose` e do `openssl`.

- O merge em `main` exige os jobs verdes.
- Tempo alvo: `api` < 5 min com o cache quente, teste de fumaça < 5 min.
- Testes instáveis (flaky) não podem ser ignorados com retry automático: devem ser corrigidos ou marcados com issue aberta e prazo.

## 9. Critérios de aceite dos testes

- [x] A jornada da §4 roda do banco vazio até o passo 11 sem intervenção manual (`go test ./...`).
- [x] Todos os valores esperados da §4 são verificados como string exata.
- [x] Os testes de concorrência (§5.1) e isolamento (§5.2) passam em 10 execuções seguidas (`go test -count=10 -run 'Concurrent|Parallel|Isolation|NeverSeesTheRows|RefusesAReference|SeesOnlyItsData' ./internal/e2e`).
- [ ] O CI bloqueia o merge quando qualquer passo falha e publica os relatórios.
- [ ] Qualquer mudança em regra de estoque, custo, totais ou financeiro que altere um valor da §4 exige atualizar este documento no mesmo PR.

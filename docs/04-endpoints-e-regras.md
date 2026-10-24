# 04 — Endpoints `/v1`, permissões e regras de negócio

Todas as rotas abaixo são relativas a `/v1`. Salvo indicação **(público)**, exigem `Authorization: Bearer <access token>`.

## 1. Padrão de CRUD (aplicado a todo recurso marcado "CRUD padrão")

Para um recurso `{r}` com permissão base `{p}`:

| Método e rota | Permissão | Descrição |
|---------------|-----------|-----------|
| `GET /{r}` | `{p}.read` | Array, `page` (base 0), `size`, `sort`, filtros `campo=valor` e `campo:operador=valor` nos campos de texto, `X-Total-Count` e `Link` (arquivo 02 §8.1) |
| `GET /{r}/count` | `{p}.read` | Total de registros, sem filtros |
| `GET /{r}/{id}` | `{p}.read` | Detalhe (inclui filhos quando houver) |
| `POST /{r}` | `{p}.create` | Cria → `201` + `Location` |
| `PUT /{r}/{id}` | `{p}.update` (`{p}.create` se o id não existir) | Substitui o registro inteiro → `204`; id inexistente → cria com esse id, `201` + `Location` |
| `DELETE /{r}/{id}` | `{p}.delete` | Exclusão física; o registro fica na lixeira (revisão `DEL` do Envers) |
| `GET /{r}/trash` | `{p}.trash` | Lixeira: revisões `delete` vigentes, mais recentes primeiro, paginadas (02 §7.3) |
| `POST /{r}/{id}/restore` | `{p}.trash` | Restaurar (mesmo id) |
| `GET /{r}/{id}/revisions` | `{p}.audit` | Histórico de revisões, mais antigo primeiro, sem paginação (02 §7.2) |
| `GET /{r}/export?format=csv` | `{p}.read` | **Prevista:** exporta a lista filtrada (CSV `;`, UTF-8 com BOM) |

Não há `PATCH` nem `/search`. `GET /{r}` é a lista das telas: filtros `campo=valor` ou `campo:operador=valor` nos campos de texto, `sort`, `page`/`size` e total em `X-Total-Count` (arquivo 02 §8.1). Documentos com fluxo (vendas, compras, OS, títulos) usam resources próprios com as mesmas rotas.

Nas tabelas das seções abaixo, a busca `q` e os filtros por faixa ou por campos que não são texto (`.gte`, `.lte`, `categoryId`, `active`...) são **previstos** para os módulos de negócio; a API de hoje só tem os filtros de texto do `CustomBaseResource`.

Recursos com imagem acrescentam `PUT /{r}/{id}/image` e `DELETE /{r}/{id}/image` (`{p}.update`). Recursos com anexos acrescentam `GET|POST /{r}/{id}/attachments`.

Documentos com status (vendas, compras, OS, títulos) **não** aceitam `PUT` fora dos status editáveis (`draft`, `quote`, `open` etc.) → `409 invalid_status_transition`.

## 2. Roles e permissões

### 2.1 Catálogo de permissões

Formato `modulo.recurso.acao` simplificado para `recurso.acao`. Ações: `read`, `create`, `update`, `delete`, `trash`, `audit` + ações específicas.

| Grupo | Permissões |
|-------|-----------|
| Empresa | `company.read`, `company.update`, `settings.update` |
| Usuários | `users.read`, `users.invite`, `users.update`, `users.delete`, `users.audit`, `roles.read`, `roles.create`, `roles.update`, `roles.delete`, `roles.audit` |
| Lojas | `stores.*` |
| Parceiros | `partners.*` |
| Catálogo | `units.*`, `brands.*`, `categories.*`, `products.*`, `products.view_cost`, `colors.*` (cadastro de exemplo) |
| Estoque | `warehouses.*`, `stock.read`, `stock.adjust`, `stock.transfer`, `stock.inventory` |
| Compras | `purchase_orders.*`, `purchase_orders.approve`, `purchase_receipts.*`, `purchase_receipts.confirm` |
| Vendas | `sales.*`, `sales.complete`, `sales.cancel`, `sales.discount_override`, `sales.view_all` (sem ela, vendedor só vê as próprias), `payment_methods.*`, `payment_terms.*`, `cash_sessions.open`, `cash_sessions.close`, `cash_sessions.read_all` |
| OS | `service_orders.*`, `service_orders.assign`, `service_orders.complete`, `service_orders.cancel`, `service_orders.view_all` (sem ela, técnico só vê as atribuídas a ele) |
| Financeiro | `financial_accounts.*`, `financial_categories.*`, `cost_centers.*`, `financial_titles.*`, `financial_titles.settle`, `financial_titles.cancel`, `financial_transactions.read`, `financial_transactions.create`, `financial_transactions.reverse`, `financial_transfers.*` |
| Relatórios | `reports.sales`, `reports.stock`, `reports.financial`, `dashboard.read` |
| Auditoria | `audit.read` |

`recurso.*` = `read, create, update, delete, trash, audit`.

### 2.2 Roles de sistema (seed)

| Permissão \ Role | owner | admin | manager | seller | technician | stock_keeper | finance |
|---|---|---|---|---|---|---|---|
| Empresa / configurações | ✔ | ✔ | leitura | — | — | — | — |
| Usuários e roles | ✔ | ✔ | leitura | — | — | — | — |
| Lojas, depósitos | ✔ | ✔ | ✔ | leitura | leitura | leitura | leitura |
| Parceiros | ✔ | ✔ | ✔ | criar/editar/ler | criar/editar/ler | ler | ✔ |
| Catálogo | ✔ | ✔ | ✔ | ler | ler | ✔ (sem custo p/ excluir) | ler |
| Ver custo do produto | ✔ | ✔ | ✔ | — | — | ✔ | ✔ |
| Estoque (ajuste, transf., inventário) | ✔ | ✔ | ✔ | ler | ler | ✔ | ler |
| Compras | ✔ | ✔ | ✔ + aprovar | — | — | criar, receber | ler |
| Vendas | ✔ | ✔ | ✔ + view_all + discount_override | criar, concluir, ler próprias, caixa | — | — | ler |
| OS | ✔ | ✔ | ✔ + view_all + assign | abrir, ler | ler atribuídas, editar, concluir | — | ler |
| Financeiro | ✔ | ✔ | ✔ | — | — | — | ✔ |
| Relatórios / dashboard | ✔ | ✔ | ✔ | vendas próprias | OS próprias | estoque | financeiro |
| Lixeira / auditoria | ✔ | ✔ | ✔ | — | — | — | — |

- `owner` passa em qualquer verificação (o `PermissionAugmentor` concede todas as permissões do catálogo; arquivo 02 §5.1).
- Roles personalizadas podem ser criadas pelo admin com qualquer combinação do catálogo.
- O último `owner` não pode ser removido nem rebaixado.

## 3. Autenticação e conta

| Método e rota | Acesso | Corpo / resposta |
|---------------|--------|------------------|
| `POST /auth/signup` | público | ver exemplo abaixo → `201` + `AuthResponse` |
| `POST /auth/signin` | público | `{ email, password, tenantId? }` → `AuthResponse` |
| `POST /auth/refresh` | público | `{ refreshToken }` → `AuthResponse` |
| `POST /auth/signout` | autenticado | `{ refreshToken, allDevices?: boolean }` → `204` |
| `POST /auth/recover-password` | público | `{ email }` → `202` |
| `POST /auth/reset-password` | público | `{ token, newPassword }` → `204` |
| `POST /auth/change-password` | autenticado | `{ currentPassword, newPassword }` → `204` |
| `GET /auth/me` | autenticado | usuário, empresa atual, roles, permissões, lojas, empresas disponíveis |
| `PUT /auth/me` | autenticado | `{ name, phone, locale }` |
| `PUT /auth/me/avatar` / `DELETE` | autenticado | multipart |
| `POST /auth/switch-tenant` | autenticado | `{ tenantId }` → `AuthResponse` em uma sessão nova; a sessão atual é revogada (02 §5.4) |
| `GET /auth/sessions` | autenticado | sessões ativas (famílias de refresh) |
| `DELETE /auth/sessions/{familyId}` | autenticado | revoga sessão |
| `GET /auth/invitations/{token}` | público | `{ companyName, email, hasAccount, expiresAt }` |
| `POST /auth/invitations/{token}/accept` | público/autenticado | `{ name?, password? }` → `AuthResponse` |

Exemplo `POST /auth/signup`:

```json
{
  "user": { "name": "Maria Souza", "email": "maria@lojadamaria.com.br", "password": "Senha@2026", "phone": "11999998888", "acceptTerms": true },
  "company": {
    "cnpj": "12.ABC.345/01DE-35",
    "legalName": "Loja da Maria Comércio LTDA",
    "tradeName": "Loja da Maria",
    "taxRegime": "simples_nacional",
    "stateRegistration": "ISENTO",
    "email": "contato@lojadamaria.com.br",
    "phone": "1133334444",
    "address": { "zipCode": "01310100", "street": "Av. Paulista", "number": "1000", "complement": "Loja 2",
                 "district": "Bela Vista", "city": "São Paulo", "cityIbgeCode": "3550308", "state": "SP" }
  }
}
```

`AuthResponse`:

```json
{
  "accessToken": "eyJ...",
  "accessTokenExpiresAt": "2026-10-20T13:15:00Z",
  "refreshToken": "q3Jk...",
  "refreshTokenExpiresAt": "2026-11-19T13:00:00Z",
  "user": { "id": "0192f5e0-...", "name": "Maria Souza", "email": "maria@lojadamaria.com.br", "phone": "11999998888",
            "locale": "pt-BR", "avatarUrl": null, "avatarThumbUrl": null },
  "company": { "id": "12ABC34501DE35", "cnpj": "12ABC34501DE35", "legalName": "Loja da Maria Comércio LTDA",
               "tradeName": "Loja da Maria", "logoUrl": null, "logoThumbUrl": null },
  "roles": ["owner"],
  "permissions": ["*"],
  "companies": [ { "tenantId": "12ABC34501DE35", "cnpj": "12ABC34501DE35", "tradeName": "Loja da Maria", "roles": ["owner"] } ]
}
```

- `company.id`, `company.cnpj` e `companies[].tenantId` são o mesmo valor: o id da empresa (CNPJ ou CPF sem máscara), que é o tenant.
- `avatarUrl`/`logoUrl` são a imagem de até 1600 px e `avatarThumbUrl`/`logoThumbUrl` a miniatura de 320 px (02 §9.3); `null` sem imagem.
- `permissions` é `["*"]` para o `owner` e a lista de códigos para os demais.
- `GET /auth/me` responde `{ user, company, roles, permissions, stores, companies }`, com os mesmos formatos, sem os tokens; `stores` são os ids das lojas do vínculo (vazio = todas).

## 4. Empresa, usuários, roles e lojas

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `GET /companies/current` | `company.read` | **Prevista:** dados da empresa do token (hoje vêm em `company` de `GET /auth/me`) |
| `PUT /companies/current` | `company.update` | **Prevista:** CNPJ **não** é editável via API (alteração cadastral exige suporte); o tenant é o `id` da empresa |
| `PUT/DELETE /companies/current/logo` | `company.update` | imagem |
| `GET/PUT /companies/current/settings` | `settings.update` | **Prevista:** `settings` JSON validado por schema |
| `GET/PUT /companies/current/sequences` | `settings.update` | **Prevista:** numeração de documentos |
| `GET /companies/current/revisions` | `company.read` | **Prevista:** histórico |
| `GET /users` | `users.read` | memberships do tenant (`id`, `user { id, name, email }`, `roles [{ id, code, name }]`, `storeIds`, `status`, `isOwner`, `jobTitle`, `commissionPercent`, `defaultStoreId`, `joinedAt`). Paginado (`page`, `size`, `X-Total-Count`, `Link`), sempre ordenado por `joinedAt`; **não** aceita filtros nem `sort` |
| `GET /users/{membershipId}` | `users.read` | |
| `PUT /users/{membershipId}` | `users.update` | `{ roleIds, storeIds, status, jobTitle, commissionPercent, defaultStoreId }` → **`200`** com o membro atualizado (não `204` como no CRUD padrão). Só um `owner` dá ou tira o perfil `owner`; o último `owner` ativo não pode ser rebaixado nem suspenso (`409 last_owner`) |
| `DELETE /users/{membershipId}` | `users.delete` | remove o vínculo (fica na lixeira); não apaga o usuário global; revoga sessões desse tenant |
| `GET /users/trash`, `POST /users/{id}/restore` | `users.delete` | o catálogo não tem `users.trash`; restaurar um vínculo que existe → `409 conflict`, e o usuário que já voltou por outro vínculo → `409 restore_conflict` |
| `GET /users/{id}/revisions` | `users.audit` | |
| `GET /users/invitations` | `users.read` | todos os convites da empresa, mais recentes primeiro, **sem paginação** (array completo, sem `X-Total-Count`) e sem `sort` |
| `POST /users/invitations` | `users.invite` | `{ email, name?, roleIds[], storeIds[] }` |
| `POST /users/invitations/{id}/resend` | `users.invite` | gera novo token |
| `DELETE /users/invitations/{id}` | `users.invite` | revoga |
| `GET /permissions` | `roles.read` | catálogo agrupado por módulo |
| `/roles` | CRUD padrão (`roles`); lixeira e restauração com `roles.delete` (o catálogo não tem `roles.trash`) | corpo `{ code, name, description, permissionCodes[] }`; roles `is_system` não podem ser excluídas; permissões de `owner` não são editáveis |
| `/stores` | CRUD padrão (`stores`) + imagem | ao criar loja, cria depósito padrão; `name` (obrigatório) é gravado e devolvido em maiúsculas; `cnpj` opcional, validado e guardado sem pontuação (02 §7.1) |

## 5. Cadastros

| Rota | Permissão | Filtros / busca (`q`) | Observações |
|------|-----------|------------------------|-------------|
| `/partners` | `partners` | `q` (nome, fantasia, documento, e-mail, telefone), `isCustomer`, `isSupplier`, `personType`, `active`, `city`, `state`, `tags` | corpo inclui `addresses[]` e `contacts[]` (upsert aninhado: itens sem `id` são criados, ausentes são excluídos, com `orphanRemoval`) |
| `GET /partners/{id}/summary` | `partners.read` | — | total comprado/vendido, títulos em aberto, última venda, OS abertas |
| `GET /partners/lookup?document=` | `partners.read` | — | busca exata por CPF/CNPJ |
| `/units` | `units` | `q` | |
| `/colors` | `colors` | filtros de texto (`name`, `rgb`) | cadastro de exemplo; corpo `{ name, rgb? }`; `name` gravado e devolvido em maiúsculas e único; `rgb` no formato `#rgb`, `#rrggbb` ou `#rrggbbaa` (02 §7.1) |
| `/brands` | `brands` | `q` | corpo com `models[]` (`{ name }`); `name` da marca e dos modelos é gravado e devolvido em maiúsculas (02 §7.1) |
| `/product-categories` | `categories` + imagem | `q`, `parentId`, `active` | `GET /product-categories/tree` retorna árvore |
| `/products` | `products` + imagem + galeria + anexos | `q` (nome, SKU, código de barras), `kind`, `categoryId` (inclui subcategorias), `brandId`, `active`, `lowStock=true`, `salePrice.gte`/`salePrice.lte`, `storeId` (para saldo) | `costPrice`/`averageCost` só retornam com `products.view_cost` |
| `GET /products/lookup?code=` | `products.read` | — | busca exata por código de barras **ou** SKU (usado no PDV e no scanner do mobile) |
| `GET /products/{id}/stock` | `stock.read` | — | saldo por depósito (`quantity`, `reserved`, `available`, `averageCost`*) |
| `GET /products/{id}/movements` | `stock.read` | `warehouseId`, `dateFrom`, `dateTo`, `reason` | kardex |
| `POST /products/{id}/images` / `DELETE /products/{id}/images/{imageId}` / `PUT /products/{id}/images/order` | `products.update` | — | galeria |
| `POST /products/bulk-price` | `products.update` | — | reajuste em lote `{ productIds | filter, mode: percent|fixed, value }` |
| `POST /products/import` | `products.create` | — | CSV com template disponível em `GET /products/import/template` (v1.1) |

## 6. Estoque

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `/warehouses` | `warehouses` | CRUD padrão |
| `GET /stock/balances` | `stock.read` | filtros `warehouseId`, `storeId`, `productId`, `categoryId`, `q`, `belowMin=true`, `nonZero=true` |
| `GET /stock/movements` | `stock.read` | filtros `productId`, `warehouseId`, `reason`, `direction`, `sourceType`, `sourceId`, `dateFrom`, `dateTo` |
| `POST /stock/adjustments` | `stock.adjust` | `{ warehouseId, reason: adjustment|loss|internal_use|initial, items: [{ productId, direction?, quantity?, newQuantity?, unitCost?, notes }] }` — `newQuantity` calcula a diferença |
| `POST /stock/movements/{id}/reverse` | `stock.adjust` | estorno de movimento manual |
| `/stock/transfers` | `stock.transfer` | CRUD padrão (status `draft`) + `POST /{id}/complete`, `POST /{id}/cancel` |
| `/inventory-counts` | `stock.inventory` | CRUD padrão + `POST /{id}/start` (snapshot dos saldos), `PUT /{id}/items` (contagem em lote `{ items: [{ productId, countedQuantity }] }`), `POST /{id}/close` (gera ajustes `inventory`), `POST /{id}/cancel` |

## 7. Compras

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `/purchase-orders` | `purchase_orders` + anexos | filtros `status`, `supplierId`, `storeId`, `dateFrom`, `dateTo`, `q` (código, fornecedor) |
| `POST /purchase-orders/{id}/send` | `purchase_orders.approve` | `draft → sent` |
| `POST /purchase-orders/{id}/cancel` | `purchase_orders.approve` | `{ reason }`; só sem recebimentos confirmados |
| `POST /purchase-orders/{id}/receive` | `purchase_receipts.create` | cria `purchase_receipt` em `draft` pré-preenchido com saldo a receber |
| `/purchase-receipts` | `purchase_receipts` + anexos | entrada avulsa (sem pedido) permitida |
| `POST /purchase-receipts/{id}/confirm` | `purchase_receipts.confirm` | efeitos em §11.2 |
| `POST /purchase-receipts/{id}/cancel` | `purchase_receipts.confirm` | estorna estoque e cancela título (se não houver parcela paga) |
| `POST /purchase-receipts/parse-nfe-xml` | `purchase_receipts.create` | (v1.1) recebe XML, retorna rascunho com fornecedor e itens casados por código de barras/SKU do fornecedor |

## 8. Vendas

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `/payment-methods` | `payment_methods` | CRUD padrão |
| `/payment-terms` | `payment_terms` | CRUD padrão; validar soma dos percentuais = 100 |
| `/sales-orders` | `sales` + anexos | filtros `status`, `customerId`, `sellerId`, `storeId`, `channel`, `dateFrom`, `dateTo`, `q` (código, cliente). Sem `sales.view_all`, filtra `seller_id = usuário` |
| `POST /sales-orders` | `sales.create` | cria `draft` ou `quote` (`"status": "quote"`). Com `"complete": true` + `payments[]` cria e conclui na mesma transação (PDV/mobile) |
| `POST /sales-orders/{id}/quote` | `sales.update` | `draft → quote` (define `validUntil`) |
| `POST /sales-orders/{id}/confirm` | `sales.update` | `draft|quote → confirmed`, reserva estoque |
| `POST /sales-orders/{id}/complete` | `sales.complete` | `{ payments: [...] }` → `completed` (§11.3) |
| `POST /sales-orders/{id}/cancel` | `sales.cancel` | `{ reason }` (§11.3) |
| `POST /sales-orders/{id}/duplicate` | `sales.create` | copia como `draft` com preços atuais |
| `GET /sales-orders/{id}/print` | `sales.read` | dados prontos para o layout de impressão (empresa, loja, cliente, itens, pagamentos, totais por extenso) |
| `POST /sales-orders/calculate` | `sales.create` | calcula totais sem persistir (carrinho do PDV/mobile) |
| `GET /cash-sessions` | `cash_sessions.read_all` (ou próprias) | |
| `GET /cash-sessions/current?storeId=` | autenticado | sessão aberta do operador ou `404` |
| `POST /cash-sessions/open` | `cash_sessions.open` | `{ storeId, financialAccountId, openingAmount }` |
| `POST /cash-sessions/{id}/withdrawal` | `cash_sessions.open` | sangria `{ amount, description }` |
| `POST /cash-sessions/{id}/supply` | `cash_sessions.open` | suprimento `{ amount, description }` |
| `GET /cash-sessions/{id}/summary` | `cash_sessions.open` | totais por forma de pagamento, esperado em dinheiro |
| `POST /cash-sessions/{id}/close` | `cash_sessions.close` | `{ closingAmountDeclared, notes }` |

Exemplo de venda rápida (PDV/mobile):

```json
POST /v1/sales-orders
{
  "channel": "mobile",
  "storeId": "0192f5e0-...",
  "customerId": null,
  "customerName": "Consumidor",
  "items": [
    { "productId": "0192f6a1-...", "quantity": "2", "unitPrice": "19.90", "discountAmount": "0.00" },
    { "productId": "0192f6a2-...", "quantity": "1", "unitPrice": "149.00", "discountPercent": "5" }
  ],
  "discountAmount": "0.00",
  "complete": true,
  "payments": [
    { "paymentMethodId": "pix-uuid", "amount": "100.00", "pixTxid": "E123..." },
    { "paymentMethodId": "cash-uuid", "amount": "80.35", "receivedAmount": "100.00" }
  ]
}
```

## 9. Ordens de serviço

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `/service-orders` | `service_orders` + anexos | filtros `status` (múltiplo), `priority`, `customerId`, `technicianId`, `storeId`, `openedFrom/To`, `promisedFrom/To`, `overdue=true`, `q` (código, cliente, equipamento, nº de série/IMEI). Sem `view_all`, técnico vê só as dele |
| `POST /service-orders` | `service_orders.create` | corpo com `customerId`, `reportedIssue`, `equipments[]`, `items[]?`, `technicianId?`, `promisedAt?`, `priority` |
| `GET /service-orders/{id}` | `service_orders.read` | inclui equipamentos, itens, histórico de status, anexos |
| `PUT /service-orders/{id}/items` | `service_orders.update` | substitui itens (upsert aninhado) |
| `PUT /service-orders/{id}/equipments` | `service_orders.update` | |
| `POST /service-orders/{id}/assign` | `service_orders.assign` | `{ technicianId }` |
| `POST /service-orders/{id}/status` | `service_orders.update` | `{ status, notes }` — valida transição (§11.4) |
| `POST /service-orders/{id}/approval` | `service_orders.update` | `{ approved: bool, approvedByName, channel }` |
| `POST /service-orders/{id}/complete` | `service_orders.complete` | `{ diagnosis, solution, warrantyDays }` → baixa estoque das peças |
| `POST /service-orders/{id}/deliver` | `service_orders.complete` | `{ payments[]?, paymentTermId?, signature?: base64 PNG }` → financeiro + `delivered` |
| `POST /service-orders/{id}/cancel` | `service_orders.cancel` | `{ reason }` |
| `PUT /service-orders/{id}/signature` | `service_orders.update` | multipart PNG (`kind=customer|technician`) |
| `GET /service-orders/{id}/print` | `service_orders.read` | dados para impressão (entrada e entrega) |
| `GET /service-orders/board` | `service_orders.read` | agrupado por status (kanban), com contagens |

## 10. Financeiro

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `/financial-accounts` | `financial_accounts` | CRUD padrão |
| `GET /financial-accounts/{id}/statement` | `financial_transactions.read` | extrato `dateFrom`, `dateTo` com saldo inicial, lançamentos e saldo final |
| `/financial-categories` | `financial_categories` | `GET /financial-categories/tree` |
| `/cost-centers` | `cost_centers` | |
| `/financial-titles` | `financial_titles` + anexos | filtros `kind` (obrigatório na UI), `status`, `partnerId`, `categoryId`, `dueFrom`, `dueTo`, `overdue`, `sourceType`, `q`. Criação manual: `{ kind, partnerId, description, categoryId, totalAmount, installments: [{ dueDate, amount }] | paymentTermId + firstDueDate }` |
| `GET /financial-installments` | `financial_titles.read` | visão por parcela (agenda de contas a pagar/receber) com os mesmos filtros |
| `POST /financial-installments/{id}/settle` | `financial_titles.settle` | baixa `{ accountId, paymentMethodId, paidAt, amount, interest, fine, discount }`; baixa parcial permitida |
| `POST /financial-installments/settle-batch` | `financial_titles.settle` | baixa em lote |
| `POST /financial-titles/{id}/cancel` | `financial_titles.cancel` | só sem baixas (ou após estornar) |
| `GET /financial-transactions` | `financial_transactions.read` | filtros `accountId`, `direction`, `kind`, `categoryId`, `dateFrom`, `dateTo` |
| `POST /financial-transactions` | `financial_transactions.create` | lançamento avulso (receita/despesa à vista) |
| `POST /financial-transactions/{id}/reverse` | `financial_transactions.reverse` | estorno (reabre a parcela, se houver) |
| `/financial-transfers` | `financial_transfers` | criar gera 2 transações; excluir estorna ambas |

## 11. Regras de negócio

### 11.1 Totais e arredondamento

- Item: `total = round2(quantity × unitPrice) − discountAmount`; se `discountPercent` for informado, `discountAmount = round2(quantity × unitPrice × discountPercent / 100)`.
- Documento: `subtotal = Σ (quantity × unitPrice)`; `discountAmount = Σ desconto dos itens + desconto geral`; `total = subtotal − discountAmount + freight + other`.
- Desconto geral é rateado proporcionalmente entre os itens (o último item absorve a diferença de centavos) — necessário para custo/margem e para NF-e futura.
- Arredondamento `HALF_UP` em 2 casas para dinheiro, 4 para custo/quantidade.
- O servidor **sempre recalcula** totais; valores de total enviados pelo cliente são ignorados.
- Desconto acima de `settings.maxDiscountPercentWithoutApproval` exige `sales.discount_override` do usuário (ou `approvedDiscountBy` + senha do gerente via `POST /auth/verify-approval` → token de aprovação de 5 min).

### 11.2 Estoque e custo

- Toda alteração de saldo ocorre **somente** por `stock_movements`, na mesma transação do documento que a origina, com `SELECT ... FOR UPDATE` na linha de `stock_balances` (criada se não existir).
- **Custo médio ponderado** (entrada): `novoCusto = (saldoAtual × custoAtual + qtdEntrada × custoUnitEntrada) / (saldoAtual + qtdEntrada)`; se o saldo atual for ≤ 0, `novoCusto = custoUnitEntrada`. Saídas usam o custo médio vigente e não o alteram.
- Custo unitário da entrada no recebimento = `(total do item + rateio de frete/outros − desconto) / quantidade`.
- `products.average_cost` = média ponderada dos depósitos (atualizada após cada entrada); `products.cost_price` = último custo de compra.
- Estoque negativo: bloqueado (`409 insufficient_stock` com lista de itens) salvo `settings.allowNegativeStock = true`. Disponível = `quantity − reserved_quantity`.
- Produtos `kind = service` ou `controls_stock = false` não geram movimento.
- Transferência concluída: `transfer_out` na origem (custo médio da origem) + `transfer_in` no destino com esse custo.
- Inventário fechado: para cada item com diferença ≠ 0 gera movimento `inventory` (entrada ou saída) com custo médio atual.

### 11.3 Venda — máquina de estados

```
draft ──► quote ──► confirmed ──► completed
  │         │  └──► expired (job)      │
  │         └──────────────┐           │
  └──► confirmed           ▼           ▼
  └──► completed (PDV)   cancelled ◄── (cancelamento com estorno)
```

| Transição | Efeitos |
|-----------|---------|
| `→ confirmed` | Reserva estoque (`reserved_quantity += qtd`). Valida estoque disponível |
| `→ completed` | Exige soma dos pagamentos = total (com troco só em `allows_change`). Exige sessão de caixa aberta se `settings.requireCashSession` e houver pagamento em dinheiro. Libera reserva (se havia), gera `stock_movements` `sale` (out), grava `unit_cost` nos itens e `total_cost`. Para cada pagamento: se `generates_receivable` (crediário/boleto) → cria `financial_title` receivable com parcelas pela condição/`installments`; senão → cria título já **pago** com uma transação `settlement` (crédito) na conta da forma de pagamento (cartão: conta `card_receivables`, vencimento D+N, valor líquido da taxa com `fee_amount` lançado como despesa "Taxas de cartão"). Dinheiro entra na conta da sessão de caixa |
| `→ cancelled` (de `draft/quote`) | Só muda status |
| `→ cancelled` (de `confirmed`) | Libera reserva |
| `→ cancelled` (de `completed`) | Exige `sales.cancel`, motivo e prazo (configurável, padrão 7 dias). Gera movimentos `sale_return` (in), estorna transações financeiras (`reversal`) e cancela títulos; se houver parcela de crediário já paga → `409` (estornar a baixa antes) |

Itens e pagamentos só são editáveis em `draft`, `quote` e `confirmed` (este último ajusta reservas).

### 11.4 Ordem de serviço — máquina de estados

```
open ─► diagnosing ─► awaiting_approval ─► approved ─► in_progress ─► completed ─► delivered
  │          │              │   └─(rejeitado)─► completed (só taxa de diagnóstico) ─┘
  │          └──────────────┴──────────────► in_progress ◄─► awaiting_parts
  └─────────── qualquer status antes de delivered ─► cancelled
```

Transições permitidas (`POST /service-orders/{id}/status`):

| De | Para |
|----|------|
| `open` | `diagnosing`, `in_progress`, `cancelled` |
| `diagnosing` | `awaiting_approval`, `in_progress`, `cancelled` |
| `awaiting_approval` | `approved` (via `/approval`), `completed` (rejeitado), `cancelled` |
| `approved` | `in_progress`, `cancelled` |
| `in_progress` | `awaiting_parts`, `completed` (via `/complete`), `cancelled` |
| `awaiting_parts` | `in_progress`, `cancelled` |
| `completed` | `delivered` (via `/deliver`), `in_progress` (reabrir, exige `service_orders.complete`) |
| `delivered`, `cancelled` | — (final) |

Efeitos:
- Toda transição grava `service_order_status_history`.
- `→ in_progress` (primeira vez): `started_at`. Itens de produto adicionados reservam estoque.
- `→ completed`: exige `diagnosis` ou `solution`; baixa estoque das peças (`service_order`, out) marcando `stock_applied`; calcula `warranty_until = completed_at + warranty_days`.
- `→ delivered`: exige pagamento(s) cobrindo o total **ou** condição de pagamento (gera títulos a receber), com as mesmas regras de financeiro da venda (§11.3). Assinatura do cliente opcional (configurável como obrigatória). Categoria financeira: "Prestação de serviços" para itens de serviço e "Vendas de mercadorias" para peças (um título com a categoria predominante na v1).
- `→ cancelled`: libera reservas; se `completed` com peças baixadas, gera `service_order_return` (in).
- Reabrir de `completed` estorna a baixa de estoque das peças.

### 11.5 Compras

| Pedido | Transição |
|--------|-----------|
| `draft → sent` | registra `sent_at` (envio por e-mail ao fornecedor fica para v1.1; v1 gera dados para PDF) |
| `sent → partially_received/received` | automática ao confirmar recebimentos (`received_quantity` acumulado) |
| `draft/sent → cancelled` | sem recebimentos confirmados |

Confirmar recebimento:
1. Rateia frete/outros entre itens (proporcional ao valor).
2. Gera `stock_movements` `purchase` (in) e recalcula custo médio; atualiza `products.cost_price`; se `update_sale_price`, atualiza `sale_price`.
3. Atualiza `received_quantity` dos itens do pedido e o status do pedido.
4. Se `generate_payable`: cria `financial_title` payable (fornecedor, categoria "Compras de mercadorias" ou a informada) com parcelas pela `payment_term` a partir de `invoice_date`.

### 11.6 Financeiro

- Status do título é derivado das parcelas: todas pagas → `paid`; alguma paga/parcial → `partial`; nenhuma → `open`.
- Baixa: `valor pago = amount_restante + juros + multa − desconto`; gera `financial_transactions` (`credit` para receivable, `debit` para payable) com `balance_after` e atualiza `financial_accounts.current_balance` (lock na conta).
- Parcela vencida (`due_date < hoje` e não paga) → `overdue` (job diário; consultas também calculam em tempo real).
- Estorno de transação de baixa reabre a parcela.
- Transferência: débito na origem + crédito na destino, ambos com `kind = transfer`.
- Sessão de caixa: abertura gera `cash_opening` (se valor > 0 e vindo de outra conta, como transferência); sangria = `cash_withdrawal` (débito); suprimento = `cash_supply` (crédito); fechamento calcula `expected = opening + vendas em dinheiro + suprimentos − sangrias − trocos` e grava `difference = declared − expected`; diferença ≠ 0 gera `cash_closing_adjustment`.
- Parcelas: divisão do total pela condição de pagamento; diferença de centavos na **primeira** parcela.

### 11.7 Validações gerais

- CPF/CNPJ válidos quando informados; e-mail válido; UF dentre as 27; CEP 8 dígitos; GTIN com dígito verificador.
- Nomes: hoje os cadastros implementados (`Color`, `Brand`, `Model`, `Store`, perfis, empresa e usuário) exigem o nome preenchido (não vazio) com até 255 caracteres (`@NotBlank @Size(max = 255)`); textos longos até 5.000 (previsto).
- Datas futuras proibidas onde não fazem sentido (`paidAt` > hoje + 0 dias, exceto agendamento).
- Referências sempre no mesmo tenant, ativas e não excluídas.

## 12. Relatórios e dashboard

### 12.1 Dashboard

| Rota | Permissão | Parâmetros | Retorno |
|------|-----------|------------|---------|
| `GET /dashboard/summary` | `dashboard.read` | `storeId?`, `period=today|7d|30d|month|custom` | vendas (qtd, total, ticket médio, comparação com período anterior), OS por status, contas a receber/pagar do dia e vencidas, saldo das contas, produtos abaixo do mínimo, top 5 produtos |
| `GET /dashboard/sales-chart` | `dashboard.read` | `period`, `groupBy=day|week|month` | série temporal de vendas |

### 12.2 Relatórios

Todo relatório é `GET /reports/{relatório}` com o parâmetro **`format=json|csv|pdf`** (padrão `json`; `Accept: application/pdf` equivale a `format=pdf`):

- `json`: linhas e totais, para as telas de relatório da web.
- `csv`: CSV `;`, UTF-8 com BOM.
- `pdf`: documento gerado na API com **JasperReports** e baixado direto (`Content-Disposition: attachment`), com cabeçalho da empresa, filtros aplicados e paginação (arquivo 02 §17).

`GET /reports` (autenticado) retorna o catálogo dos relatórios que o usuário pode emitir, com título, descrição, permissão, parâmetros (nome, tipo, obrigatório, valores permitidos) e formatos. As telas de relatório dos clientes são montadas a partir dele.

| Relatório (`{relatório}`) | Permissão | Parâmetros | Conteúdo | PDF |
|---------------------------|-----------|------------|----------|-----|
| `price-list` — Lista de preços | `products.read` | `categoryId?` (inclui subcategorias), `brandId?`, `kind=product|service|all`, `activeOnly=true`, `withStock=false`, `storeId?` (saldo), `orderBy=name|sku|category` | SKU, código de barras, nome, unidade, preço de venda, preço promocional vigente e, com `withStock`, disponível na loja; agrupado por categoria. Custo e margem só com `products.view_cost` (`withCost=true`) | retrato |
| `stock-position` — Posição de estoque | `reports.stock` | `warehouseId?` (todos se vazio), `categoryId?`, `nonZero=true`, `belowMin=false` | por produto e depósito: físico, reservado, disponível, mínimo, localização | paisagem |
| `stock-valuation` — Valorização do estoque | `reports.stock` | `warehouseId?`, `categoryId?` | qtd × custo médio, subtotal por categoria e total geral | retrato |
| `stock-movements` — Movimentação (kardex) | `reports.stock` | `productId?`, `warehouseId?`, `dateFrom`, `dateTo`, `reason?` | saldo inicial, cada movimento (data, motivo, documento, entrada, saída, saldo, custo médio) e saldo final | paisagem |
| `low-stock` — Estoque baixo | `reports.stock` | `warehouseId?` | abaixo do mínimo + sugestão de compra | retrato |
| `inventory-count-sheet` — Folha de contagem | `stock.inventory` | `countId` | itens do inventário com campo em branco para a quantidade contada (impressão para contagem manual) | retrato |
| `abc-curve` — Curva ABC | `reports.sales` | `dateFrom`, `dateTo`, `criterion=revenue|quantity|margin`, `storeId?`, `categoryId?`, `thresholdA=80`, `thresholdB=95` | produtos ordenados pelo critério com valor, % do total, % acumulado e classe (§12.3); resumo por classe (nº de produtos, % dos itens, % do valor) | paisagem |
| `sales` — Vendas | `reports.sales` | `dateFrom`, `dateTo`, `groupBy=day|product|category|seller|customer|payment_method`, `storeId?` | linhas agregadas com qtd, total, custo, margem | paisagem |
| `sales-orders` — Vendas detalhadas | `reports.sales` | `dateFrom`, `dateTo`, `status?`, `sellerId?`, `customerId?`, `storeId?` | cada venda com número, data, cliente, vendedor, formas de pagamento, desconto e total | paisagem |
| `commissions` — Comissões | `reports.sales` | período, vendedor/técnico | comissões | retrato |
| `service-orders` — Ordens de serviço | `reports.sales` | período, técnico | qtd por status, tempo médio de atendimento, faturamento | retrato |
| `financial-titles` — Contas a pagar/receber | `reports.financial` | `kind=payable|receivable`, `dateFrom`, `dateTo` (vencimento), `status?`, `partnerId?` | parcelas com vencimento, parceiro, documento, valor, pago e saldo; totais por status | paisagem |
| `cash-flow` — Fluxo de caixa | `reports.financial` | `dateFrom`, `dateTo`, `accountId?`, `mode=realized|projected` | entradas/saídas por dia + saldo acumulado | retrato |
| `dre` — DRE simplificado | `reports.financial` | `month` ou período | DRE por `dre_group` (regime de competência) | retrato |
| `aging` — Vencidos por faixa | `reports.financial` | `kind` | vencidos por faixa (1–30, 31–60, 61–90, >90) | retrato |
| `cash-session` — Fechamento de caixa | operador da sessão ou `cash_sessions.read_all` | `sessionId` | abertura, vendas por forma de pagamento, sangrias/suprimentos, esperado, declarado e diferença | retrato |

- Período obrigatório nos relatórios com `dateFrom`/`dateTo`, com no máximo 366 dias; datas interpretadas no fuso da empresa.
- Relatórios com mais de `REPORT_MAX_ROWS` linhas (padrão 20.000) retornam `422 report_too_large`, pedindo filtros mais restritos.
- As mesmas regras de visibilidade das telas valem nos relatórios: sem `sales.view_all`, `sales`, `sales-orders` e `commissions` trazem só as vendas do próprio vendedor; sem `service_orders.view_all`, `service-orders` traz só as OS do técnico; colunas de custo e margem exigem `products.view_cost`.
- Novos relatórios entram no catálogo com template `.jrxml` próprio (arquivo 02 §17) e teste de geração.

### 12.3 Curva ABC — regra

1. Somar o critério por produto no período, só vendas `completed` (devoluções e cancelamentos abatidos): `revenue` = total líquido dos itens, `quantity` = quantidade, `margin` = total − custo.
2. Ordenar de forma decrescente (empate: maior quantidade, depois nome) e calcular o % de cada produto e o % acumulado sobre o total.
3. Classe **A** enquanto o acumulado (incluindo o produto) for ≤ `thresholdA` (padrão 80%); **B** até `thresholdB` (padrão 95%); **C** o restante. O primeiro produto é sempre A.
4. Produtos sem venda no período não aparecem (opção `includeZero=true` os lista como C com valor zero).
5. Percentuais com 2 casas (HALF_UP); o último produto absorve a diferença de arredondamento para o acumulado fechar em 100,00%.

## 13. Utilitários

| Rota | Acesso | Observações |
|------|--------|-------------|
| `GET /utils/cep/{cep}` | autenticado ou público (usado no signup; rate limit na CDN, 02 §8.3) | cache 30 dias |
| `GET /utils/cnpj/{cnpj}` | idem | razão social, fantasia, endereço, CNAE, situação; cache 7 dias |
| `GET /utils/ibge/cities?state=SP` | autenticado | lista de municípios com código IBGE (cache) |
| `GET /utils/banks` | autenticado | lista de bancos (código COMPE) |
| `GET /enums` | autenticado | todos os enums com rótulos pt-BR (status, tipos) — evita duplicar rótulos nos clientes |

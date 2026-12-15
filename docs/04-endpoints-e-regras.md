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
| `PUT /{r}/{id}` | `{p}.update` (`{p}.create` se o id não existir) | Substitui o registro inteiro → `204`; id inexistente → cria com esse id, `201` + `Location`; id de um registro de outra empresa → `409` (o id é chave do banco compartilhado) |
| `DELETE /{r}/{id}` | `{p}.delete` | Exclusão física; o registro fica na lixeira (revisão de exclusão do histórico, 02 §7.2) |
| `GET /{r}/trash` | `{p}.trash` | Lixeira: revisões `delete` vigentes, mais recentes primeiro, paginadas (02 §7.3) |
| `POST /{r}/{id}/restore` | `{p}.trash` | Restaurar (mesmo id) |
| `GET /{r}/{id}/revisions` | `{p}.audit` | Histórico de revisões, mais antigo primeiro, sem paginação (02 §7.2) |
| `GET /{r}/export?format=csv` | `{p}.read` | exporta a lista filtrada, todas as páginas (CSV `;`, UTF-8 com BOM; 02 §8.1); acima de `REPORT_MAX_ROWS` linhas, `422 too_many_rows` |

Não há `PATCH` nem `/search`. `GET /{r}` é a lista das telas: filtros `campo=valor` ou `campo:operador=valor` nos campos de texto, `sort`, `page`/`size` e total em `X-Total-Count` (arquivo 02 §8.1). Documentos com fluxo (vendas, compras, OS, títulos) usam resources próprios com as mesmas rotas.

Nas tabelas das seções abaixo, a busca `q` e os filtros (`campo=valor`, `campo:gte=...`, `categoryId`, `active`...) seguem as regras do CRUD genérico (`02-api.md` §8.1): texto, booleanos, UUID, números e datas.

Recursos com imagem acrescentam `PUT /{r}/{id}/image` e `DELETE /{r}/{id}/image` (`{p}.update`). Recursos com anexos acrescentam `GET|POST /{r}/{id}/attachments`.

Documentos com status (vendas, compras, OS, títulos) **não** aceitam `PUT` fora dos status editáveis (`draft`, `quote`, `open` etc.) → `409 invalid_status_transition`.

## 2. Roles e permissões

### 2.1 Catálogo de permissões

Formato `modulo.recurso.acao` simplificado para `recurso.acao`. Ações: `read`, `create`, `update`, `delete`, `trash`, `audit` + ações específicas.

| Grupo | Permissões |
|-------|-----------|
| Empresa | `company.read`, `company.update`, `settings.update`, `contract_templates.*` (os contratos da venda e da OS, §8.1) |
| Usuários | `users.read`, `users.invite`, `users.update`, `users.audit`, `roles.read`, `roles.create`, `roles.update`, `roles.delete`, `roles.audit` |
| Lojas | `stores.*` |
| Parceiros | `partners.*` |
| Catálogo | `units.*`, `brands.*`, `categories.*`, `products.*`, `products.view_cost`, `colors.*` (cadastro de exemplo) |
| Estoque | `warehouses.*`, `stock.read`, `stock.adjust`, `stock.transfer`, `stock.inventory` |
| Compras | `purchase_orders.*`, `purchase_orders.approve`, `purchase_receipts.*`, `purchase_receipts.confirm` |
| Vendas | `sales.*`, `sales.complete`, `sales.cancel`, `sales.discount_override`, `sales.view_all` (sem ela, vendedor só vê as próprias), `sales.offline` (vender sem conexão, com `offlineAt`), `payment_methods.*`, `payment_terms.*`, `cash_sessions.open`, `cash_sessions.close`, `cash_sessions.read_all` |
| OS | `service_orders.*`, `service_orders.assign`, `service_orders.complete`, `service_orders.cancel`, `service_orders.view_all` (sem ela, técnico só vê as atribuídas a ele), `service_orders.offline` (abrir sem conexão, com `offlineAt`), `service_order_questions.*` (o questionário de abertura: `read` para quem abre e atende OS, as demais para quem cadastra as perguntas) |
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
| Questionário de abertura da OS | ✔ | ✔ | ✔ | ler | ler | — | — |
| Contratos (§8.1) | ✔ | ✔ | ✔ | — | — | — | — |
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
| `POST /auth/signin` | público | `{ email, password, tenantId? }` → `AuthResponse`; com a verificação em duas etapas, `{ mfaRequired: true, challenge, challengeExpiresAt }` (02 §5.6) |
| `POST /auth/mfa/verify` | público | `{ challenge, code }` (código do aplicativo ou de recuperação) → `AuthResponse`; código errado → `401 invalid_code` (conta para o bloqueio de 15 minutos); desafio vencido → `401 token_expired` |
| `GET /auth/mfa` | autenticado | `{ enabled, enabledAt, recoveryCodesLeft }` |
| `POST /auth/mfa/setup` | autenticado | → `{ secret, otpauthUrl }` (um segredo novo a cada chamada); já ativa → `409 mfa_enabled` |
| `POST /auth/mfa/enable` | autenticado | `{ code }` do aplicativo → `{ recoveryCodes }` (10, mostrados só agora); encerra as outras sessões; sem setup → `409 mfa_setup_required`; código errado → `422 code` |
| `POST /auth/mfa/disable` | autenticado | `{ code }` do aplicativo ou de recuperação → `204`; desativada → `409 mfa_disabled` |
| `POST /auth/mfa/recovery-codes` | autenticado | `{ code }` do aplicativo → `{ recoveryCodes }`; os antigos deixam de valer |
| `POST /auth/social` | público | `{ provider: google\|apple, idToken, nonce?, tenantId? }` (02 §5.7) → `AuthResponse` ou o desafio da verificação em duas etapas, como o `signin`; vincula pelo e-mail verificado a conta do provedor ainda sem vínculo. Token inválido → `401 invalid_social_token`; sem usuário com o e-mail → `401 social_account_not_found`; desativado para a pessoa → `403 social_login_disabled`; provedor sem client id → `503 social_login_unavailable` |
| `GET /auth/social` | autenticado | `{ enabled, disabledAt, disabledBy (owner\|platform), providers, identities [{ provider, email, createdAt, lastUsedAt }] }`; `providers` são os provedores ligados na API |
| `POST /auth/social/link` | autenticado | `{ provider, idToken, nonce? }` → o status acima; a conta é de outro usuário → `409 social_identity_taken`; já há uma do provedor → `409 social_identity_exists`; desativado → `403 social_login_disabled` |
| `DELETE /auth/social/{provider}` | autenticado | desvincula → o status; sem vínculo → `404` |
| `POST /auth/refresh` | público | `{ refreshToken }` → `AuthResponse` |
| `POST /auth/signout` | autenticado | `{ refreshToken, allDevices?: boolean }` → `204` |
| `POST /auth/recover-password` | público | `{ email }` → `202` |
| `POST /auth/reset-password` | público | `{ token, newPassword }` → `204` |
| `POST /auth/change-password` | autenticado | `{ currentPassword, newPassword }` → `204` |
| `POST /auth/verify-approval` | membro ativo | `{ email, password }` de um membro ativo com `sales.discount_override` (ou o dono) → `{ approvalToken, approvedBy, approverName, expiresAt }`, token de 5 min para o vendedor que pediu; qualquer recusa é `403 approval_denied` (nunca `401`); senhas erradas contam no bloqueio da conta do aprovador, como no signin |
| `GET /auth/me` | autenticado | usuário, empresa atual, roles, permissões, lojas, empresas disponíveis |
| `PUT /auth/me` | autenticado | `{ name, phone, locale }` |
| `PUT /auth/me/avatar` / `DELETE` | autenticado | multipart |
| `POST /auth/switch-tenant` | autenticado | `{ tenantId }` → `AuthResponse` em uma sessão nova; a sessão atual é revogada (02 §5.4) |
| `GET /auth/sessions` | autenticado | sessões ativas (famílias de refresh) |
| `DELETE /auth/sessions/{familyId}` | autenticado | revoga sessão |
| `GET /auth/invitations/{token}` | público | `{ companyName, email, hasAccount, expiresAt }` |
| `POST /auth/invitations/{token}/accept` | público/autenticado | `{ name?, password? }` → `AuthResponse`; quem já tem conta com a verificação em duas etapas e prova a senha (não a sessão) recebe o desafio, como no signin |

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
| `GET /companies/current` | `company.read` | o cadastro da empresa do token: `cnpj`, `legalName`, `tradeName`, `taxRegime`, `stateRegistration`, `email`, `phone`, endereço (`zipCode`, `street`, `number`, `complement`, `district`, `city`, `cityIbgeCode`, `state`), `logoUrl`, `logoThumbUrl` |
| `PUT /companies/current` | `company.update` | o cadastro inteiro (o que fica de fora é esvaziado), respondido como o `GET`; o CNPJ **não** muda (é o tenant; alteração cadastral exige suporte); e-mail em minúsculas, UF em maiúsculas; `cnae` com 7 dígitos (a máscara `4751-2/01` é aceita e tirada), `website` http(s) com domínio (sem esquema ganha `https://`), senão `422` |
| `PUT/DELETE /companies/current/logo` | `company.update` | imagem |
| `GET /companies/current/settings` | qualquer membro ativo (os clientes aplicam as regras) | `maxDiscountPercentWithoutApproval` (texto, 2 casas), `quoteValidityDays`, `defaultWarrantyDays`, `allowNegativeStock`, `requireCashSession` (02 §11) |
| `PUT /companies/current/settings` | `settings.update` | só os campos enviados mudam: percentual de 0 a 100 com até 2 casas, validade de 1 a 365 dias, garantia de 0 a 3650 dias (`422`), os dois booleanos; respondido como o `GET` |
| `GET/PUT /companies/current/sequences` | `settings.update` | **Prevista:** numeração de documentos |
| `GET /companies/current/revisions` | `company.read` | **Prevista:** histórico |
| `GET /users` | `users.read` | memberships do tenant (`id`, `user { id, name, email, mfaEnabled, socialLoginEnabled, socialProviders }`, `roles [{ id, code, name }]`, `storeIds`, `status`, `isOwner`, `jobTitle`, `commissionPercent`, `defaultStoreId`, `joinedAt`). Paginado (`page`, `size`, `X-Total-Count`, `Link`), sempre ordenado por `joinedAt`; **não** aceita filtros nem `sort` |
| `GET /users/{membershipId}` | `users.read` | |
| `PUT /users/{membershipId}` | `users.update` | `{ roleIds, storeIds, status, jobTitle, commissionPercent, defaultStoreId }` → **`200`** com o membro atualizado (não `204` como no CRUD padrão). Só um `owner` dá ou tira o perfil `owner`; o último `owner` ativo não pode ser rebaixado nem suspenso (`409 last_owner`) |
| ~~`DELETE /users/{membershipId}`~~ | — | **não existe:** um vínculo nunca é excluído, nem vai para lixeira; a pessoa sai da empresa sendo bloqueada (`PUT` com `status: suspended`), o que revoga as sessões desse tenant, e volta sendo aprovada (`status: active`). Não há `users.delete`, `GET /users/trash` nem `POST /users/{id}/restore` |
| `GET /users/{id}/revisions` | `users.audit` | |
| `POST /users/{membershipId}/reset-mfa` | `users.update` e ser `owner` | emergência: desliga a verificação em duas etapas do membro (02 §5.6); as sessões dele acabam, ele recebe e-mail e o histórico ganha `mfaResetAt` → `200` com o membro. Não `owner` → `403`; o próprio → `409 self`; vínculo não ativo → `409 membership_inactive`; desativada → `409 mfa_disabled` |
| `POST /users/{membershipId}/disable-social-login` | `users.update` e ser `owner` | a pedido do membro: desliga o login com Google e Apple dele (02 §5.7), desvincula as contas, encerra as sessões (menos a de quem desliga o próprio), manda e-mail; o histórico ganha `socialLoginDisabledAt` → `200` com o membro. Não `owner` → `403`; vínculo não ativo → `409 membership_inactive`; já desligado → `409 social_login_disabled` |
| `POST /users/{membershipId}/enable-social-login` | `users.update` e ser `owner` | religa → `200` com o membro; ligado → `409 social_login_enabled`; desligado pelo suporte → `403 social_login_disabled_by_platform`; membro de outras empresas → `403 multi_company_user` |
| `GET /users/invitations` | `users.read` | todos os convites da empresa, mais recentes primeiro, **sem paginação** (array completo, sem `X-Total-Count`) e sem `sort` |
| `POST /users/invitations` | `users.invite` | `{ email, name?, roleIds[], storeIds[] }` |
| `POST /users/invitations/{id}/resend` | `users.invite` | gera novo token |
| `DELETE /users/invitations/{id}` | `users.invite` | revoga |
| `GET /permissions` | `roles.read` | catálogo agrupado por módulo |
| `/roles` | CRUD padrão (`roles`); lixeira e restauração com `roles.delete` (o catálogo não tem `roles.trash`) | corpo `{ code, name, description, permissionCodes[] }`; roles `is_system` não podem ser excluídas; permissões de `owner` não são editáveis |
| `/stores` | CRUD padrão (`stores`) + imagem | ao criar loja, cria depósito padrão; `name` (obrigatório) é gravado e devolvido em maiúsculas; `cnpj` opcional, validado e guardado sem pontuação (02 §7.1); `openingHours` opcional, texto livre até 500 caracteres (o horário de funcionamento, impresso nos documentos). Desde 2026-12-12: `stateRegistration`, `email`, `phone` e o endereço (`zipCode` de 8 dígitos, `street`, `number`, `complement`, `district`, `city`, `cityIbgeCode`, `state` UF), que saem na impressão da venda, do orçamento e da OS (`store.address`, `store.phone`) quando a loja os tem; `isHeadquarters` (a loja do cadastro é a matriz; marcar outra tira a marca da anterior; um PUT sem o campo a mantém); a foto em `PUT/DELETE /stores/{id}/image` (`stores.update`), devolvida em `imageUrl`/`imageThumbUrl` |

## 5. Cadastros

| Rota | Permissão | Filtros / busca (`q`) | Observações |
|------|-----------|------------------------|-------------|
| `/partners` | `partners` | `q` (nome, fantasia, documento, e-mail, telefone, celular), `isCustomer`, `isSupplier`, `personType`, `active` e os demais campos simples; **previstos:** `city`, `state` (do endereço) e `tags` | corpo inclui `addresses[]` e `contacts[]` (upsert aninhado: itens sem `id` são criados, ausentes são excluídos, com `orphanRemoval`). `document` opcional, único, validado como CPF (`individual`) ou CNPJ (`company`) e gravado sem pontuação; pelo menos um de `isCustomer`/`isSupplier`; no máximo um endereço `isDefault`; UF entre as 27 e CEP com 8 dígitos; `defaultPaymentTermId` deve existir |
| `GET /partners/{id}/summary` | `partners.read` | — | `totalSold`/`salesCount`/`lastSaleAt` (vendas concluídas), `totalPurchased`/`receiptsCount` (recebimentos confirmados), `openReceivable`, `overdueReceivable`, `openPayable` (parcelas em aberto) e `openServiceOrders` (não entregues nem canceladas) |
| `GET /partners/lookup?document=` | `partners.read` | — | busca exata por CPF/CNPJ (com ou sem pontuação); `404` se não houver |
| `/units` | `units` | `q` (código, descrição) | `code` gravado em maiúsculas e único; `decimals` de 0 a 4 |
| `/colors` | `colors` | filtros de texto (`name`, `rgb`) | cadastro de exemplo; corpo `{ name, rgb? }`; `name` gravado e devolvido em maiúsculas e único; `rgb` no formato `#rgb`, `#rrggbb` ou `#rrggbbaa` (02 §7.1) |
| `/brands` | `brands` | `q` | corpo com `models[]` (`{ name }`); `name` da marca e dos modelos é gravado e devolvido em maiúsculas (02 §7.1) |
| `/product-categories` | `categories` + imagem (`PUT/DELETE /{id}/image`, `categories.update`) | `q` (nome, slug), `parentId`, `active` | `GET /product-categories/tree` retorna a árvore (`[{ data, children }]`, por `sortOrder` e nome). `slug` gerado do nome quando vazio (sem acentos, minúsculas e hífens) e único; até 3 níveis, sem ciclos (inclusive ao mover uma categoria com filhas); com filhas ou produtos não pode ser excluída (`409`) |
| `/products` | `products` + imagem (`PUT/DELETE /{id}/image`) + galeria; anexos **previstos** | `q` (nome, SKU, código de barras), `kind`, `categoryId` (inclui subcategorias), `brandId`, `active`, `salePrice:gte`/`salePrice:lte` (sintaxe de operadores do 02 §8.1) e os demais campos simples; **previstos (F5):** `lowStock=true`, `storeId` (para saldo) | `costPrice`/`averageCost` só retornam com `products.view_cost` (sem ela vêm `null`, e o `PUT` mantém o custo gravado); `averageCost` é somente leitura (mantido pelo estoque). `sku` em maiúsculas e único; `barcode` GTIN-8/12/13/14 com dígito verificador e único; `unitId` obrigatório e, com `categoryId`/`brandId`, deve existir; `kind = service` grava `controlsStock = false`; `promoEndsAt` depois de `promoStartsAt`; `maxStock` ≥ `minStock`. Excluir o produto exclui a galeria (os arquivos ficam para a restauração, 02 §9.5) |
| `GET /products/lookup?code=` | `products.read` | — | busca exata por código de barras **ou** SKU (usado no PDV e no scanner do mobile); `404` se não houver |
| `GET /products/{id}/stock` | `stock.read` | — | **Prevista (F5):** saldo por depósito (`quantity`, `reserved`, `available`, `averageCost`*) |
| `GET /products/{id}/movements` | `stock.read` | `warehouseId`, `dateFrom`, `dateTo`, `reason` | **Prevista (F5):** kardex |
| `GET /products/{id}/images` (`products.read`), `POST /products/{id}/images` (multipart `file`, `altText?` → `201`, vai para o fim), `DELETE /products/{id}/images/{imageId}`, `PUT /products/{id}/images/order` (`{ imageIds }` com todas as imagens) | `products.update` | — | galeria; cada item `{ id, productId, url, thumbUrl, altText, sortOrder }` |
| `POST /products/bulk-price` | `products.update` | — | reajuste em lote `{ productIds[] \| categoryId (com subcategorias), mode: percent\|fixed, value }` → `{ updated }`. `percent`: preço × (1 + value/100); `fixed`: preço + value (pode ser negativo). Arredonda em 2 casas (HALF_UP); um preço que ficaria negativo → `422` e nada muda |
| `POST /products/import` | `products.create` | — | CSV com template disponível em `GET /products/import/template` (v1.1) |

## 6. Estoque

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `/warehouses` | `warehouses` | CRUD padrão |
| `GET /stock/balances` | `stock.read` | filtros `warehouseId`, `storeId`, `productId` (pode repetir, até 100: os saldos dos cards de uma lista numa chamada só), `categoryId`, `q`, `belowMin=true`, `nonZero=true` |
| `GET /stock/movements` | `stock.read` | filtros `productId`, `warehouseId`, `reason`, `direction`, `sourceType`, `sourceId`, `dateFrom`, `dateTo` |
| `POST /stock/adjustments` | `stock.adjust` | `{ warehouseId, reason: adjustment|loss|internal_use|initial, items: [{ productId, direction?, quantity?, newQuantity?, unitCost?, notes }] }` — `newQuantity` calcula a diferença |
| `POST /stock/movements/{id}/reverse` | `stock.adjust` | estorno de movimento manual |
| `/stock/transfers` | `stock.transfer` | CRUD padrão (status `draft`) + `POST /{id}/complete`, `POST /{id}/cancel` |
| `/inventory-counts` | `stock.inventory` | CRUD padrão + `POST /{id}/start` (snapshot dos saldos), `PUT /{id}/items` (contagem em lote `{ items: [{ productId, countedQuantity }] }`), `POST /{id}/close` (gera ajustes `inventory`), `POST /{id}/cancel` |
| `GET /products/{id}/stock`, `GET /products/{id}/movements` | `stock.read` | saldo por depósito e kardex do produto; `/products?lowStock=true[&storeId=]` lista os abaixo do mínimo |

Implementado na F5. Os custos (`averageCost`, `unitCost`, `totalCost`) voltam `null` sem `products.view_cost`. O ajuste responde `201 { id, movements }`; `loss`/`internal_use` só saem, `initial` só entra. O escopo do inventário é `full`, `category` (com subcategorias) ou `selected` (itens informados no create); `PUT /items` aceita um produto fora do snapshot. Transferência e inventário só mudam e são excluídos em `draft`/`open` (`409 invalid_status`).

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `GET /stock/lots` | `stock.read` | localiza lotes e números de série: filtros `q` (código, SKU, nome), `code`, `productId`, `warehouseId`, `storeId`, `kind=serial\|lot`, `inStock=true`, `expiresBefore=yyyy-mm-dd`; ordem por validade (FEFO, sem validade por último); cada item traz o saldo e `balances` (onde está: depósito, loja, quantidade) |
| `GET /stock/lots/{id}` | `stock.read` | o lote e onde ele está |
| `GET /stock/lots/{id}/trace` | `stock.read` | `{ lot, events }`: o caminho do lote, da compra ao cliente — cada movimentação com depósito, loja, documento (`sourceType`, `sourceId`, `documentCode`) e o parceiro (`partnerRole` `supplier` na compra, `customer` na venda e na OS) |

### 6.3 Rastreamento por número de série ou lote/validade

O rastreamento é opcional por produto (`products.tracking`: `none` padrão, `serial` ou `lot`). Só produto que controla estoque é rastreado (serviço fica `none`); `serial` não aceita fração. O rastreamento só muda com o estoque do produto zerado em todos os depósitos (saldo, reserva e lotes) — `422 tracking`.

- **Itens com lotes.** Os itens do recebimento de compra, da venda, da OS (peças) e da transferência têm `lots: [{ code, quantity, expirationDate?, manufacturingDate? }]`; o ajuste de estoque aceita o mesmo `lots` por item. Nos rascunhos os lotes são opcionais; na confirmação do recebimento, na conclusão da venda/OS/transferência e no ajuste, um produto rastreado exige lotes que somam exatamente a quantidade do item (`422 items[i].lots`). Produto sem rastreamento não aceita lotes. Códigos repetidos no item se somam.
- **Número de série** é um lote de 1 unidade: cada série tem quantidade 1 e está, no máximo, em um lugar — a entrada de uma série que já tem saldo é `422`.
- **Lote** nasce na primeira entrada do código, com validade e fabricação (validade ≥ fabricação); uma entrada posterior com outra validade é `422`, sem validade herda a do lote. A saída de um código que não existe ou sem saldo naquele depósito é `422` / `409 insufficient_stock` com o caminho `items[i].lots[j]`.
- **Saldo.** `stock_lot_balances` é mantido pelo mesmo service que mantém `stock_balances`, na mesma transação, travando os lotes em ordem; `stock_movement_lots` guarda quanto de cada lote cada movimento levou (o kardex `GET /stock/movements` devolve `lots: [{ lotId, code, quantity }]`).
- **Exceções sem lotes:** a venda offline (PDV sem conexão), os estornos e as devoluções/cancelamentos de documento concluído movem o produto mesmo sem lotes (os estornos e cancelamentos devolvem os lotes do movimento original quando os há).
- **Inventário.** A contagem de inventário não inclui produtos rastreados (escopo `full`/`category` os ignora, `selected` os recusa com `422`): o acerto deles é o ajuste com lotes.
- **NF-e.** A importação da NF-e do fornecedor (§7.1) lê o grupo `rastro` (`nLote`, `qLote`, `dFab`, `dVal`) e preenche os lotes dos itens de produtos `lot` quando somam a quantidade.
- **NF-e de saída.** A NF-e da venda e das peças da OS envia os lotes no grupo `rastro` dos itens (os com data de fabricação e validade e número de até 20 caracteres); as séries e os demais lotes vão no `infAdProd` do item (11 §5).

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
| `POST /purchase-receipts/parse-nfe-xml` | `purchase_receipts.create` | `{ xml }` (nfeProc ou NFe): a nota lida, com o fornecedor e o produto da empresa de cada item (§7.1) |
| `POST /purchase-receipts/nfe-by-key` | `purchase_receipts.create` | `{ key }`: a mesma resposta, com o XML buscado na SEFAZ pela distribuição de DF-e (11 §13) |
| `POST /purchase-receipts/import-nfe` | `purchase_receipts.create` | o recebimento em `draft` da nota, com os produtos e o fornecedor novos, numa transação → `201` (§7.1) |

Implementado na F5, exceto os anexos e o título a pagar (F6); a importação da NF-e em 2026-12-15. Totais, `number`/`code` e `status` são calculados pelo servidor; o desconto do documento é a soma dos descontos dos itens; `/receive` responde `201` com o recebimento e o `Location`, e leva o frete e os outros custos do pedido só no primeiro recebimento. Receber mais que o saldo do item do pedido → `422`.

### 7.1 Importação da NF-e do fornecedor

- **Leitura** (`parse-nfe-xml`, `nfe-by-key` → `NfeImportPreview`): a chave (com o dígito), número, série,
  emissão, o emitente (`supplier`, com `partnerId` do parceiro de mesmo documento, ou `null`), o destinatário
  (`forThisCompany`: o CNPJ da empresa ou da mesma raiz; outro só avisa), os totais e cada item com
  `code` (cProd), `barcode` (GTIN válido), descrição, NCM, CEST, unidade (`unitId` da unidade de mesmo
  código), quantidade, `unitCost` = vProd / quantidade, desconto, e `product` + `match`: pelo **código de
  barras** (`barcode`), pela **descrição** num recebimento anterior do mesmo fornecedor (`history`) ou pelo
  **código do fornecedor** (`supplierSku`) num pedido (`supplier_code`). `receipt` é o recebimento não
  cancelado que já tem a chave. Recusa (`422`, campo `xml`) o que não é NF-e, a chave inválida, a nota não
  autorizada (`cStat` ≠ 100/150), sem itens ou com mais de 500.
- **Importação** (`import-nfe`, `NfeImportRequest`): o `xml` e cada item da nota uma vez, com `productId`
  ou `newProduct` (`sku`, padrão o cProd com `-2`, `-3`… se ocupado; `name`, padrão a descrição;
  `unitId`, padrão a da unidade da nota ou `UN`; `salePrice`; o GTIN, NCM e CEST da nota), e opcionais
  `quantity` (na unidade do estoque: a caixa vira unidades; o custo é vProd / quantidade) e
  `newSalePrice`. O fornecedor: `supplierId`, ou o parceiro com o documento do emitente (um cliente passa
  a fornecedor, `partners.update`), ou um novo com o endereço da nota (`partners.create`). Produtos novos
  pedem `products.create`. O recebimento leva número, série, chave e data da nota, a descrição de cada
  item como na nota (é ela que acha o produto na próxima nota do fornecedor), o frete (`vFrete`) e os
  outros custos (`vNF − vProd + vDesc − vFrete`: IPI, ST, seguro, outras despesas), de modo que o total
  é o da nota. A chave já recebida → `409 nfe_already_received`. Os `422` dos cadastros vêm em
  `items[i].newProduct.*` e `supplier.*`.

## 8. Vendas

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `/payment-methods` | `payment_methods` | CRUD padrão; `q` (nome); `kind` entre os tipos do 03 §8; `financialAccountId` deve existir |
| `/payment-terms` | `payment_terms` | CRUD padrão; `q` (nome); `installments` de 1 a 48 `{ days, percent }`, percentuais somando exatamente 100 e prazos crescentes |
| `/sales-orders` | `sales` + anexos | filtros `status`, `customerId`, `sellerId`, `storeId`, `channel`, `dateFrom`, `dateTo`, `q` (código, cliente). Sem `sales.view_all`, filtra `seller_id = usuário` |
| `POST /sales-orders` | `sales.create` | cria `draft` ou `quote` (`"status": "quote"`). Com `"complete": true` + `payments[]` cria e conclui na mesma transação (PDV/mobile). Aceita o `id` do cliente: se já existe, `200` com a venda (reenvio do desktop). `offlineAt` (desktop e celular, com `sales.offline`): `issueDate` = o dia dele, o estoque pode ficar negativo e `stockReview` marca a venda (12 §4.2); entra no caixa aberto naquela hora, mesmo já fechado (`lateEntry`, 13 §3.3) |
| `POST /sales-orders/{id}/quote` | `sales.update` | `draft → quote` (define `validUntil`) |
| `POST /sales-orders/{id}/review` | `sales.update` | desmarca `stockReview` (a venda offline sem estoque foi conferida, 12 §4.2); idempotente |
| `POST /sales-orders/{id}/confirm` | `sales.update` | `draft|quote → confirmed`, reserva estoque |
| `POST /sales-orders/{id}/complete` | `sales.complete` | `{ payments: [...] }` → `completed` (§11.3) |
| `POST /sales-orders/{id}/cancel` | `sales.cancel` | `{ reason }` (§11.3) |
| `POST /sales-orders/{id}/duplicate` | `sales.create` | copia como `draft` com preços atuais |
| `GET /sales-orders/{id}/print` | `sales.read` | dados prontos para o layout de impressão (empresa, loja com o `openingHours`, cliente, itens, pagamentos, totais por extenso) e o `contract` de compra e venda preenchido (§8.1) |
| `POST /sales-orders/calculate` | `sales.create` | calcula totais sem persistir (carrinho do PDV/mobile) |
| `GET /cash-sessions` | `cash_sessions.read_all` (ou próprias) | |
| `GET /cash-sessions/current?storeId=` | autenticado | sessão aberta do operador ou `404` |
| `POST /cash-sessions/open` | `cash_sessions.open` | `{ storeId, financialAccountId, openingAmount }` |
| `POST /cash-sessions/{id}/withdrawal` | `cash_sessions.open` | sangria `{ amount, description }` |
| `POST /cash-sessions/{id}/supply` | `cash_sessions.open` | suprimento `{ amount, description }` |
| `GET /cash-sessions/{id}/summary` | `cash_sessions.open` | totais por forma de pagamento, esperado em dinheiro e `pendingDevices` (os aparelhos do operador com vendas na fila: o fechamento avisa, 13 §3.3) |
| `POST /cash-sessions/{id}/close` | `cash_sessions.close` | `{ closingAmountDeclared, notes }` |

Implementado na F6:
- Criação com `status: "quote"` ou rascunho; `complete: true` exige também `sales.complete`. `generalDiscountAmount` (ou `discountPercent`) é o desconto geral; `discountAmount` volta como o total dos descontos. `unitPrice` ausente = preço atual (promoção vigente). `sellerId` é o usuário, salvo para quem tem `sales.view_all`.
- Desconto total acima de `settings.maxDiscountPercentWithoutApproval` (padrão 10%) do subtotal sem `sales.discount_override` → `403 discount_requires_approval`; um preço unitário abaixo do preço de referência (o atual, ou o que o item já tinha na venda, ou numa venda offline o menor desde ela) conta como desconto (API-14); quem aprova fica em `approvedDiscountBy`. Sem a permissão, o `approvalToken` do corpo aprova: o token de um gerente, de `POST /auth/verify-approval`, dado a este vendedor nesta empresa (vencido ou inválido → `403 approval_expired`/`approval_invalid`).
- Sem `sales.view_all`, a venda de outro vendedor responde `404`; `totalCost` e `unitCost` voltam `null` sem `products.view_cost`.
- `GET /cash-sessions` mostra só as do operador sem `cash_sessions.read_all`. `POST /cash-sessions/open` aceita `fromAccountId`, que transfere a abertura de outra conta (`cash_opening`). A venda entra na sessão aberta do operador na loja; o dinheiro cai na conta da sessão. A venda com `offlineAt` entra na sessão do operador na loja que estava aberta naquela hora (a mais nova, se houver duas); se ela já foi fechada, a venda fica com `lateEntry`, o esperado do fechamento cresce pelo dinheiro dela, a diferença é refeita, o ajuste do fechamento é corrigido pelo mesmo valor (a conta fica com o contado) e `lateCash` da sessão soma esse dinheiro. Sem sessão que cubra o `offlineAt`, a aberta agora; sem nenhuma, `409 cash_session_required` (13 §3.3).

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

### 8.1 Contratos

A venda tem o **contrato de compra e venda** e a OS o **contrato de prestação de serviços**. Cada
empresa pode personalizar o texto de cada um; sem o seu, vale o texto padrão da plataforma
(`api/internal/contracts/defaults.go`).

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `/contract-templates` | `contract_templates` + lixeira e histórico | CRUD padrão; `kind` (`sale` ou `service_order`, um por empresa: o segundo → `409`; não muda no `PUT`), `name` (o título impresso, até 255), `body` (até 50.000) |
| `GET /contract-templates/defaults` | `contract_templates.read` | os textos padrão `[{ kind, name, body, fields: [{ key, label, example }] }]`: o editor parte deles e mostra os campos de cada tipo |

O texto:
- `{{campo}}` é um campo, sem diferença de maiúsculas e com espaços dentro das chaves aceitos
  (`{{ Cliente.Nome }}`). Um campo que não é do tipo → `422` em `body` ("Campo desconhecido no
  contrato: {{...}}"); um campo sem valor no documento sai como `________________`, para ser
  preenchido à mão.
- Uma linha que começa com `# ` é um título; `**texto**` é negrito; uma linha em branco separa os
  parágrafos. O título do contrato é o `name`.

Os campos:

| Campo | Tipo | Valor |
|-------|------|-------|
| `cliente.nome`, `cliente.documento` (`CPF …`/`CNPJ …`), `cliente.rg_ie`, `cliente.endereco`, `cliente.telefone` (o celular, senão o fixo), `cliente.email` | os dois | do cliente; o endereço é o padrão, senão o principal, senão o primeiro. Na venda sem cliente, o nome é "Consumidor final" |
| `empresa.nome`, `empresa.fantasia`, `empresa.documento`, `empresa.endereco`, `empresa.telefone`, `empresa.email`, `empresa.cidade` | os dois | da empresa (a cidade é a do foro dos textos padrão) |
| `loja.nome`, `data`, `data_extenso` | os dois | a loja do documento e o dia da impressão |
| `os.numero`, `os.abertura`, `os.previsao`, `os.problema`, `os.equipamentos`, `os.garantia_dias`, `os.total`, `os.total_extenso` | OS | os equipamentos como "Celular Samsung A54 (série X, IMEI Y)", separados por `; ` |
| `venda.numero`, `venda.data`, `venda.entrega`, `venda.itens`, `venda.pagamento`, `venda.total`, `venda.total_extenso` | venda | os itens como "2 UN Produto"; os pagamentos como "Cartão de crédito em 3x: R$ 300,00" |

O `/print` da venda e o da OS trazem `contract: { kind, name, body }` com os campos já preenchidos
(o texto da empresa, senão o padrão); o cliente imprime o texto como vem. A reimpressão usa o texto
atual, não o de quando o documento foi emitido.

## 9. Ordens de serviço

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `/service-orders` | `service_orders` + anexos | filtros `status` (múltiplo), `priority`, `customerId`, `technicianId`, `storeId`, `openedFrom/To`, `promisedFrom/To`, `overdue=true`, `q` (código, cliente, equipamento, nº de série/IMEI). Sem `view_all`, técnico vê só as dele |
| `POST /service-orders` | `service_orders.create` | corpo com `customerId`, `reportedIssue`, `equipments[]`, `items[]?`, `answers[]?` (o questionário, §11.4.1), `technicianId?`, `promisedAt?`, `priority`. Aceita o `id` do cliente (já existe → `200`) e `offlineAt` (com `service_orders.offline`), que vira o `openedAt` (12 §4.3) |
| `GET /service-orders/{id}` | `service_orders.read` | inclui equipamentos, itens e histórico de status (os anexos em `/attachments`) |
| `PUT /service-orders/{id}/items` | `service_orders.update` | substitui itens (upsert aninhado) |
| `PUT /service-orders/{id}/equipments` | `service_orders.update` | |
| `POST /service-orders/{id}/assign` | `service_orders.assign` | `{ technicianId }` |
| `POST /service-orders/{id}/status` | `service_orders.update` | `{ status, notes }` — valida transição (§11.4) |
| `POST /service-orders/{id}/approval` | `service_orders.update` | `{ approved: bool, approvedByName, channel }` |
| `POST /service-orders/{id}/complete` | `service_orders.complete` | `{ diagnosis, solution, warrantyDays }` → baixa estoque das peças |
| `POST /service-orders/{id}/deliver` | `service_orders.complete` | `{ payments[]?, paymentTermId?, signature?: base64 PNG }` → financeiro + `delivered` |
| `POST /service-orders/{id}/cancel` | `service_orders.cancel` | `{ reason }` |
| `PUT /service-orders/{id}/signature` | `service_orders.update` | multipart PNG (`kind=customer|technician`) |
| `GET /service-orders/{id}/print` | `service_orders.read` | dados para impressão (entrada e entrega), com a loja e o seu `openingHours`, o endereço do cliente e o `contract` de prestação de serviços preenchido (§8.1) |
| `GET /service-orders/{id}/attachments` | `service_orders.read` | fotos e PDFs da OS, com links assinados (`url`, `thumbUrl`) |
| `POST /service-orders/{id}/attachments` | `service_orders.update` | multipart `file` (imagem ou PDF; outro tipo → `415`), `kind?` (`photo`, `document`, `other`), `description?`, `fileName?`; até 30 por OS; cancelada → `409` |
| `DELETE /service-orders/{id}/attachments/{attachmentId}` | `service_orders.update` | |
| `GET /service-orders/board` | `service_orders.read` | agrupado por status (kanban), com contagens |
| `/service-order-questions` | `service_order_questions` + lixeira e histórico | as perguntas do questionário de abertura da empresa (§11.4.1): `question`, `answerType` (`text`, `yes_no`, `choice`), `options[]` (2 a 20, só na escolha), `required`, `position`, `active`; `q` procura na pergunta |

Implementado na F7:
- Sem `service_orders.view_all`, a OS é visível só para o técnico atribuído e para quem a abriu (`attendantId`); a outra responde `404`. `passwordHint` só vai para o técnico (e `view_all`); `unitCost` só com `products.view_cost`. Atribuir na criação também exige `service_orders.assign`.
- `PUT` (inteiro), `/items` e `/equipments` valem até `awaiting_parts`; com as peças reservadas, a reserva acompanha. Só a OS `open` é excluída; as demais são canceladas.
- `/status` aceita `diagnosing`, `awaiting_approval`, `in_progress`, `awaiting_parts` e `cancelled` (este com `notes` como motivo); `approved` vem de `/approval`, `completed` de `/complete` e `delivered` de `/deliver`; transição fora da §11.4 → `409 invalid_transition`. A recusa em `/approval` mantém `awaiting_approval` com `approvalStatus = rejected`, de onde `/complete` conclui.
- `/deliver` sem pagamentos usa `paymentTermId` (o informado ou o da OS) e gera um título a receber; total zero entrega sem cobrança. Os pagamentos ficam em `service_order_payment` e a OS os traz em `payments` (só leitura: a forma com `paymentMethodName` e `paymentMethodKind`, o valor, as parcelas, o valor entregue, a autorização), para a NF-e das peças (11 §11.1). A assinatura em base64 (PNG, com ou sem o prefixo `data:`) é gravada na mesma transação da entrega.
- `q` procura no código, contato, defeito, nome do cliente e nos equipamentos (tipo, modelo, série, IMEI); `/board` traz as colunas de `open` a `completed`, com a contagem e até 50 OS cada.

## 10. Financeiro

| Rota | Permissão | Observações |
|------|-----------|-------------|
| `/financial-accounts` | `financial_accounts` | CRUD padrão; `q` (nome, banco); `storeId` deve existir; `bankCode` com 3 dígitos. `currentBalance` é somente leitura: começa no saldo inicial e anda com os lançamentos; o saldo inicial só muda enquanto a conta não tem lançamentos (`422`) |
| `GET /financial-accounts/{id}/statement` | `financial_transactions.read` | extrato `dateFrom`, `dateTo` (padrão: os últimos 30 dias) com saldo inicial, créditos, débitos, lançamentos e saldo final |
| `/financial-categories` | `financial_categories` | `GET /financial-categories/tree` (por código e nome); `q` (código, nome). A categoria pai deve existir e ter o mesmo `kind`, sem ciclos; `isSystem` é somente leitura, e as do seed (02 §11) não podem ser excluídas (`409 system_record`) |
| `/cost-centers` | `cost_centers` | CRUD padrão; `q` (código, nome) |
| `/financial-titles` | `financial_titles` + anexos | filtros `kind` (obrigatório na UI), `status`, `partnerId`, `categoryId`, `dueFrom`, `dueTo`, `overdue`, `sourceType`, `q`. Criação manual: `{ kind, partnerId, description, categoryId, totalAmount, installments: [{ dueDate, amount }] | paymentTermId + firstDueDate, repeat? }`. `repeat: { frequency: weekly\|monthly\|yearly, count: 2–60 }` (só na criação) cria este título e `count-1` cópias, com a emissão, a competência e os vencimentos um período depois a cada uma (o dia 31 cai no último dia dos meses mais curtos); cada uma é um título manual que se altera, paga e cancela sozinho, com `recurrence: { frequency, count, number, firstTitleId }` (só leitura) |
| `GET /financial-installments` | `financial_titles.read` | visão por parcela (agenda de contas a pagar/receber) com os mesmos filtros |
| `POST /financial-installments/{id}/settle` | `financial_titles.settle` | baixa `{ accountId, paymentMethodId, paidAt, amount, interest, fine, discount }`; baixa parcial permitida |
| `POST /financial-installments/settle-batch` | `financial_titles.settle` | baixa em lote |
| `POST /financial-titles/{id}/cancel` | `financial_titles.cancel` | só sem baixas (ou após estornar) |
| `GET /financial-transactions` | `financial_transactions.read` | filtros `accountId`, `direction`, `kind`, `categoryId`, `dateFrom`, `dateTo` |
| `POST /financial-transactions` | `financial_transactions.create` | lançamento avulso (receita/despesa à vista) |
| `POST /financial-transactions/{id}/reverse` | `financial_transactions.reverse` | estorno (reabre a parcela, se houver) |
| `/financial-transfers` | `financial_transfers` | criar gera 2 transações; excluir estorna ambas |

Implementado na F6. O título manual pode trazer `installments` (soma = total) ou `paymentTermId` + `firstDueDate`; sem nenhum, é uma parcela no `firstDueDate` (ou na emissão). Títulos de vendas e recebimentos (`sourceType` ≠ `manual`) só mudam pelo documento (`409 source_document`). Na baixa, `amount` é o principal (padrão: o restante) e o lançamento é `amount + interest + fine − discount`; `GET /financial-installments` também aceita `q` e responde a parcela com o código, o parceiro e `overdue`. O estorno de transferência é a exclusão dela, e os lançamentos do caixa saem pelas ações do caixa (`409 not_reversible`).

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

#### 11.4.1 Questionário e fotos da abertura

- Cada empresa cadastra as perguntas da abertura da OS em `/service-order-questions` (quem tem
  `service_order_questions.create/update`: o owner, o admin e o gerente por padrão). A pergunta é de
  texto livre, sim/não (respondida `Sim` ou `Não`; a API aceita também sim/não/yes/no/true/false) ou
  escolha entre 2 e 20 opções distintas; `position` dá a ordem. Uma pergunta respondida não é
  excluída (`409`, a FK): é desativada (`active = false`) e deixa de ser perguntada.
- A OS guarda as respostas em `answers[]` (`service_order_answer`): `questionId`, `answer` e, só
  leitura, `line` e o texto e o tipo da pergunta quando foi respondida (`question`, `answerType`),
  para a pergunta mudada depois não alterar as OS. Resposta em branco é descartada; a mesma
  pergunta duas vezes, uma pergunta de outra empresa ou inativa (salvo se a OS já a tinha), ou a
  resposta fora do tipo → `422` em `answers[i].*`. As respostas saem na ordem do questionário, no
  `GET`, nas listas, no `/print` e na sincronização.
- Na criação **com conexão** (sem `offlineAt`), toda pergunta ativa obrigatória precisa de resposta
  (`422` em `answers`). A OS aberta sem conexão (desktop, celular) fica dispensada: o aparelho pode
  não ter tido as perguntas novas. O `PUT` sem `answers` mantém as respostas; com `answers`, as
  substitui.
- As perguntas vão para os clientes offline pela sincronização (entidade `service_order_question`).
- As fotos da abertura (várias) sobem por `POST /service-orders/{id}/attachments`, uma por arquivo,
  logo depois de a OS ser criada: a web as escolhe no formulário e as envia em seguida; o celular as
  põe na fila (07 §10.5). A falha de uma foto não desfaz a OS.

### 11.5 Compras

| Pedido | Transição |
|--------|-----------|
| `draft → sent` | registra `sent_at` (envio por e-mail ao fornecedor fica para v1.1; v1 imprime: `GET /purchase-orders/{id}/print`, `purchase_orders.read`, devolve empresa, loja, fornecedor com o endereço padrão, o pedido, a condição de pagamento e o total por extenso, e o web imprime em A4 ou salva em PDF em `/print/purchase-orders/:id`) |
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
| `GET /dashboard/summary` | `dashboard.read` | `storeId?`, `period=today|7d|30d|month|custom` | vendas (qtd, total, ticket médio, comparação com período anterior), vendas para revisar (`salesToReview`), OS por status, contas a receber/pagar do dia e vencidas, saldo das contas, produtos abaixo do mínimo, top 5 produtos |
| `GET /dashboard/sales-chart` | `dashboard.read` | `period`, `groupBy=day|week|month` | série temporal de vendas |

Implementado na F10:
- `period=custom` pede `dateFrom` e `dateTo` (até 366 dias); o período anterior da comparação tem o mesmo número de dias, logo antes. O gráfico tem `30d` como padrão e traz todos os pontos do período, também os sem venda (semana a partir de segunda).
- `summary` → `{ dateFrom, dateTo, sales { current, previous: { count, total, averageTicket }, totalChangePercent }, serviceOrders [{ status, count }] (de open a completed), receivable/payable { today, overdue } (saldo das parcelas), accounts [{ id, name, kind, balance }], lowStock (nº de produtos), topProducts [{ productId, sku, name, quantity, total }] }`.
- Visibilidade das telas: sem `sales.view_all`, só as vendas do usuário; sem `service_orders.view_all`, só as OS dele (técnico ou atendente); `receivable`/`payable` só com `financial_titles.read` e `accounts` só com `financial_accounts.read` (sem a permissão, `null`).

### 12.2 Relatórios

Todo relatório é `GET /reports/{relatório}` com o parâmetro **`format=json|csv|pdf`** (padrão `json`; `Accept: application/pdf` equivale a `format=pdf`):

- `json`: linhas e totais, para as telas de relatório da web.
- `csv`: CSV `;`, UTF-8 com BOM.
- `pdf`: documento gerado pela própria API (`api/internal/reports/pdf.go`) e baixado direto (`Content-Disposition: attachment`), com cabeçalho da empresa, filtros aplicados e paginação (arquivo 02 §17).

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

Implementado na F10:
- **Catálogo:** `[{ id, title, description, permission, orientation, params [{ name, label, type (date|month|uuid|enum|boolean|decimal), required, defaultValue, values }], columns [{ key, label, type, sum }], formats }]`.
- **JSON:** `{ report, title, filters [texto], columns (as visíveis), rows, totals { count, <coluna somada> }, notes [texto], generatedAt }`. Linhas de relatório agrupado trazem `group`.
- **CSV:** `;`, UTF-8 com BOM, CRLF, números com vírgula decimal sem separador de milhar, datas `dd/MM/yyyy`; a primeira coluna é o grupo, quando houver. Nome do arquivo como o do PDF.
- Parâmetro com tipo ou valor inválido → `422` no campo; parâmetro desconhecido é ignorado.
- `price-list`: preço promocional só quando vigente; custo (médio) e margem só com `withCost=true` e `products.view_cost`; `orderBy` ordena dentro de cada categoria.
- `stock-valuation` exige também `products.view_cost` (é todo custo); custo médio ponderado pelos depósitos.
- `stock-movements`: agrupado por produto e depósito, com as linhas "Saldo inicial" (saldo após o último movimento antes do período) e "Saldo final"; o documento é o código do pedido, recebimento, OS, transferência ou inventário.
- `low-stock`: produtos com estoque controlado e mínimo > 0 cujo disponível está abaixo do mínimo; compra sugerida até o máximo (ou o mínimo, sem máximo).
- `inventory-count-sheet`: não imprime a quantidade esperada (contagem cega); permissão `stock.inventory`.
- `abc-curve`: `criterion=margin` sem `products.view_cost` → `403`; `0 < thresholdA ≤ thresholdB ≤ 100`; as notas trazem o resumo por classe. Com `includeZero`, quem absorve o arredondamento é o último produto com valor.
- `sales`: vendas concluídas no período (`completedAt`); `count` é o nº de vendas; por forma de pagamento, total dos pagamentos e sem custo.
- `sales-orders`: pela data de emissão, em qualquer situação (`status` filtra).
- `commissions` (`userId`): vendedores sobre o líquido dos itens das vendas concluídas, com o percentual do item ou, sem ele, o do membro; técnicos sobre os serviços das OS entregues, com o percentual do membro.
- `service-orders`: pelas OS abertas no período; notas com o tempo médio (abertura → conclusão) e o faturamento das entregues.
- `financial-titles`: `kind` obrigatório; agrupado por situação da parcela; as canceladas só com `status=cancelled`.
- `cash-flow`: saldo inicial = saldos de abertura das contas + transações antes do período; sem `accountId`, as transferências entre contas ficam de fora. `projected` soma, de hoje em diante, os saldos das parcelas em aberto pelo vencimento (de todas as contas).
- `dre`: `month` (AAAA-MM) ou `dateFrom`/`dateTo`. Títulos não cancelados pela competência (ou emissão) e transações com categoria que não são baixa de título (manuais, taxas de cartão), pelo `dre_group` da categoria; categoria sem grupo vai para "Outras". Despesas negativas; % sobre a receita bruta.
- `aging`: posição de hoje, por parceiro.
- `cash-session`: a permissão é `cash_sessions.open` (só a própria sessão) ou `cash_sessions.read_all`; outra sessão → `404`.

### 12.3 Curva ABC — regra

1. Somar o critério por produto no período, só vendas `completed` (devoluções e cancelamentos abatidos): `revenue` = total líquido dos itens, `quantity` = quantidade, `margin` = total − custo.
2. Ordenar de forma decrescente (empate: maior quantidade, depois nome) e calcular o % de cada produto e o % acumulado sobre o total.
3. Classe **A** enquanto o acumulado (incluindo o produto) for ≤ `thresholdA` (padrão 80%); **B** até `thresholdB` (padrão 95%); **C** o restante. O primeiro produto é sempre A.
4. Produtos sem venda no período não aparecem (opção `includeZero=true` os lista como C com valor zero).
5. Percentuais com 2 casas (HALF_UP); o último produto absorve a diferença de arredondamento para o acumulado fechar em 100,00%.

## 13. Utilitários

> A sincronização dos apps offline (`GET /v1/sync/changes`, `/v1/sync/events`) está no 12 §3; o perfil `mobile` e os aparelhos (`/v1/sync/devices`), no 13 §3.

| Rota | Acesso | Observações |
|------|--------|-------------|
| `GET /utils/cep/{cep}` | público (usado no signup; rate limit na CDN, 02 §8.3) | `{ zipCode, street, district, city, cityIbgeCode, state }`; BrasilAPI e, se ela falhar (que não seja CEP inexistente), ViaCEP; CEP com ou sem hífen, 8 dígitos (`422`); inexistente → `404`; cache 30 dias |
| `GET /utils/cnpj/{cnpj}` | idem | `{ cnpj, legalName, tradeName, status, openedAt, cnae { code, description }, email, phone, address { zipCode, street, number, complement, district, city, cityIbgeCode, state } }` da BrasilAPI; CNPJ sem pontuação (a `/` não cabe no caminho) e válido (`422`); inexistente → `404`; cache 7 dias. O CNPJ alfanumérico só é encontrado quando a BrasilAPI passar a tê-lo |
| `GET /utils/ibge/cities?state=SP` | autenticado | `[{ ibgeCode, name }]` por nome, da API do IBGE; UF inválida → `422`; cache 30 dias |
| `GET /utils/service-codes?q=` | autenticado | Até 20 `[{ code, description, item }]` da lista de serviços nacional da NFS-e (Anexo B v1.01, embutida): pelo começo do código (com ou sem pontos) ou por todas as palavras da descrição, sem acento (11 §11.2) |
| `GET /utils/service-codes/{code}` | autenticado | Um código da lista (`14.01.01` ou `140101`), ou `404` |
| `GET /utils/banks` | autenticado | `[{ code, name, fullName, ispb }]` com código COMPE de 3 dígitos, por código (da BrasilAPI; bancos sem código ficam de fora); cache 30 dias |
| `GET /enums` | autenticado | `{ nome: [{ value, label }] }` com os enums dos cadastros e as UFs, rótulos pt-BR (`Util/Enums.cs`; o teste `UtilTest.EnumsHaveLabels` confere que exige token e que os enums têm rótulo). Cresce a cada fase |

- Os caches ficam em memória em cada instância (como o cache de segundo nível, 02 §7.5) e não guardam falhas.
- Serviço externo fora do ar ou lento (conexão 3 s, leitura 5 s) → `503 lookup_unavailable`; com `EXTERNAL_LOOKUPS_ENABLED=false` → `503 lookups_disabled`. Os clientes deixam preencher à mão nesses casos.

## 13.1 Assinatura (`/v1/billing`)

A assinatura da empresa (10 §3.3). O signup começa o teste do plano padrão.

| Rota | Observações |
|------|-------------|
| `GET /billing/subscription` | qualquer membro ativo: `status` (`trialing`, `active`, `past_due`, `read_only`, `canceled`), `readOnly`, `plan`, `nextPlan` (descida agendada), `trialEndsAt`, `periodStart`, `periodEnd`, `lastPaidAt`, `usage { users, stores, fiscalDocuments }` (usuários = vínculos ativos + convites pendentes; notas = as do mês, 11 §11.3), `discountPercent`, `discountUntil`, `credit` (saldo), `openInvoice` (a fatura em aberto que vence primeiro) |
| `GET /billing/plans` | os planos ativos e públicos, por ordem e preço |
| `PUT /billing/subscription/plan` | `{ planId }`, `billing.manage` (só o dono): no teste, ou para um plano de preço igual ou maior, vale na hora; para um mais barato, fica em `nextPlan` até o fim do período; o plano atual cancela a troca agendada; o uso tem de caber (`409 plan_limit`); assinatura cancelada → `409 subscription_canceled`; a fatura em aberto é reprecificada |
| `GET /billing/invoices` | `billing.manage`, paginada, mais novas primeiro (sem as canceladas): `number`, `plan`, `periodStart`, `periodEnd`, `amount`, `discount`, `creditApplied`, `total`, `refunded`, `refundable`, `paidAmount`, `status` (`open`, `paid`, `void`, `refunded`), `dueAt`, `paidAt`, `paymentMethod` (`pix`, `credit_card`, `debit_card`, `boleto`, `account_money`, `manual`, `credit`), `paymentId` |
| `GET /billing/invoices/{id}` | mais `refunds` (`amount`, `reason`, `mercadoPagoRefundId`, `by`, `createdAt`); a lista e o detalhe trazem `nfse` (`id`, `status`, `number`, `environment`: a última NFS-e da fatura, emitida pela decisao.net, 11 §8) ou nulo |
| `GET /billing/invoices/{id}/nfse/pdf` e `/xml` | `billing.manage`: um link temporário do PDF ou do XML da NFS-e da fatura (autorizada ou cancelada); sem ela → `404` |
| `GET /billing/invoices/{id}/checkout` | o que o Payment Brick precisa: `publicKey`, `amount`, `payerEmail`, e `pending` (o Pix ainda à espera, com o QR code); fora de aberto → `409 invoice_not_open`; sem Mercado Pago (token e chave pública) → `503 billing_unavailable` |
| `POST /billing/invoices/{id}/payments` | `{ paymentMethodId, token, issuerId, payer { email, identification { type, number } } }` do Brick (`pix`, ou a bandeira e o token do cartão), `X-Idempotency-Key` opcional: o pagamento do total da fatura, em uma parcela; responde `{ payment { id, status, statusDetail, paymentMethod, pix { qrCode, qrCodeBase64, ticketUrl, expiresAt } }, invoice }`; cartão aprovado paga a fatura; recusado → `422 payment_rejected`; Pix: o mesmo QR code enquanto vale; falha do Mercado Pago → `502 payment_provider_error` |
| `POST /billing/invoices/{id}/confirm` | `{ paymentId }`, enquanto o Pix espera: lê o pagamento no Mercado Pago e o aplica; de outra fatura → `422`; responde a fatura e `paymentStatus` |
| `POST /billing/mercadopago/webhook` | público: a notificação do Mercado Pago (`x-signature` conferida com `MERCADOPAGO_WEBHOOK_SECRET` → `401 invalid_signature`), gravada uma vez em `payment_event`; o pagamento é lido no Mercado Pago; erro → 5xx, e o Mercado Pago tenta de novo |

Limites: convidar, reenviar um convite vencido, aceitar convite, reativar um vínculo, criar ou
restaurar loja além do plano → `409 plan_limit`. Somente leitura: toda escrita fora de `/v1/auth` e
`/v1/billing` → `402 subscription_read_only`; as leituras seguem.

A tela Assinatura abre o pagamento com `?pay=<fatura>` (o link da faixa de aviso) e, com um Pix à espera, chama `confirm` a cada 5 s.

## 13.2 Fiscal (`/v1/fiscal`)

As rotas, as regras e os erros estão em 11 §3: `GET`/`PUT /fiscal/settings`, `PUT`/`DELETE /fiscal/certificate`, `PUT /fiscal/prefecture-credentials`, `GET /fiscal/cities/{ibge}` (`fiscal.read` para ler, `fiscal.manage` para mudar). `PUT /companies/current` aceita `municipalRegistration` (até 50).

As notas (11 §4, §5): `POST /service-orders/{id}/nfse`, `POST /sales-orders/{id}/nfe` e `POST /service-orders/{id}/nfe` (as peças da OS entregue, 11 §11.1) (`fiscal.issue`, `202`), `GET /fiscal-documents` (filtros `kind`, `status`, `sourceType`, `sourceId`, `from`, `to`; lista com `Link` e `X-Total-Count`) e `GET /fiscal-documents/{id}` (`fiscal.read`), `POST /fiscal-documents/{id}/refresh` e `/email` (`fiscal.issue`), `POST /fiscal-documents/{id}/cancel` (`fiscal.manage`), `GET /fiscal-documents/{id}/pdf` e `/xml` (`fiscal.read`, um link temporário). Os eventos da NF-e (11 §11.4): `POST /fiscal-documents/{id}/correction` (`fiscal.issue`; `{ text }`, a carta de correção de uma NF-e autorizada; responde a nota com `corrections`, que também vem em `GET /fiscal-documents/{id}`), `POST /fiscal/inutilizations` (`fiscal.manage`; `{ series, start, end, reason }` → `201`) e `GET /fiscal/inutilizations` (`fiscal.read`, paginada), `POST /fiscal-events/{id}/refresh` (`fiscal.issue`) e `GET /fiscal-events/{id}/pdf` e `/xml` (`fiscal.read`). Códigos: `fiscal_not_ready`, `fiscal_document_exists`, `fiscal_no_services`, `fiscal_mixed_services`, `fiscal_customer_document`, `fiscal_customer_required`, `fiscal_customer_address`, `fiscal_customer_ie`, `fiscal_no_products`, `fiscal_products`, `fiscal_rejected`, `fiscal_cancel_expired`, `fiscal_correction_nfse`, `fiscal_correction_limit`, `invalid_status`, `plan_limit` (as notas do mês chegaram ao limite do plano, 11 §11.3).

## 14. Plataforma (`/v1/platform`)

Rotas de quem opera o SaaS (10 §3.1), com contas e tokens próprios: um token de empresa não entra
aqui (`401 token_invalid`), nem um da plataforma nas rotas de empresa. Toda rota além do login
exige um operador (`403 forbidden` para outro papel) e lê de novo a conta e a sessão a cada
pedido: conta bloqueada → `403 account_blocked`; sessão encerrada → `401 token_invalid`. Cada
escrita grava `platform_audit` na mesma transação.

| Rota | Observações |
|------|-------------|
| `POST /platform/auth/signin` | `{ email, password }` → `{ step, challenge, challengeExpiresAt }`; `step` é `totp` ou, sem segundo fator ainda, `setup` com `secret` (base32) e `otpauthUrl` (um segredo novo a cada tentativa); o desafio vale 5 minutos. Senha errada → `401 invalid_credentials`; 5 falhas seguidas (senha ou código) travam 15 minutos → `401 account_locked`; conta bloqueada (só com a senha certa) → `403 account_blocked` |
| `POST /platform/auth/verify` | `{ challenge, code }` → `{ accessToken, accessTokenExpiresAt, refreshToken, refreshTokenExpiresAt, account }`; o código vale um passo de 30 s antes e depois, e uma vez só; no `setup` liga o segundo fator. Código errado → `401 invalid_code`; desafio vencido → `401 token_expired` |
| `POST /platform/auth/refresh` | `{ refreshToken }`: gira o par; um refresh usado de novo encerra a sessão; a sessão dura no máximo 12 h |
| `POST /platform/auth/signout` | `{ refreshToken }` → `204`; encerra a sessão |
| `GET /platform/auth/me` | a conta: `id, email, name, role, status, partnerId, mfaEnabled, lastLoginAt, createdAt` |
| `PUT /platform/auth/password` | `{ currentPassword, newPassword }` → `204`; a política de senha das empresas; as outras sessões acabam |
| `GET /platform/companies?q=&status=&subscription=` | paginada, mais novas primeiro; `q` busca em nome, razão social, CNPJ e e-mail; `subscription` filtra pela situação da assinatura; itens com `members` (vínculos ativos), `owners` (e-mails dos donos), `lastAccessAt`, `blockedAt`, `blockedReason`, `plan` (nome), `subscriptionStatus`, `trialEndsAt` |
| `GET /platform/companies/{id}` | mais `stores`, `subscription` (como em `GET /billing/subscription`) e `users` (`userId, name, email, status, roles, blockedAt, lastLoginAt`) |
| `POST /platform/companies/{id}/subscription/plan` | `{ planId }`: o plano muda na hora (qualquer plano ativo, mesmo acima do uso); a troca agendada pelo dono cai; responde o detalhe da empresa |
| `POST /platform/companies/{id}/subscription/trial` | `{ trialEndsAt }` (no futuro): novo fim do teste, para quem nunca pagou um mês; a fatura em aberto é cancelada e a situação recalculada; fora do teste → `409 not_trialing` |
| `PUT /platform/companies/{id}/subscription/discount` | `{ percent, months }`: desconto (0,01 a 100%) nas faturas dos meses que começam nos próximos `months` (1 a 120; nulo: sempre); `percent` nulo ou 0 tira; reprecifica a fatura em aberto |
| `POST /platform/companies/{id}/credits` | `{ amount, reason }`: crédito abatido das próximas faturas (a em aberto na hora; coberta, paga) |
| `GET /platform/invoices?q=&status=&companyId=` | paginada, mais novas primeiro; `q` busca empresa, CNPJ ou número; `status=overdue`: em aberto e vencidas |
| `GET /platform/invoices/{id}` | a fatura com os reembolsos |
| `POST /platform/invoices/{id}/refund` | `{ amount, reason }` (sem `amount`: o que resta): paga pelo Mercado Pago, reembolsa lá (`X-Idempotency-Key`); paga por fora, só registra; tudo devolvido → `refunded`; nada a devolver → `409 invoice_not_paid` |
| `POST /platform/invoices/{id}/mark-paid` | `{ note }`: baixa manual da fatura em aberto (`payment_method = manual`) |
| `POST /platform/invoices/{id}/nfse` | `202`: emite a NFS-e de uma fatura paga (paga antes de a emissão estar ligada, ou depois de uma rejeitada ou cancelada); não paga ou de valor zero → `409 invoice_not_paid`; já há uma viva → `409 fiscal_document_exists`; emitente incompleto → `422 fiscal_not_ready` |
| `GET /platform/fiscal/settings` | o emitente da plataforma (11 §8): os dados, `address`, `nfse` (ligada, ambiente, códigos, alíquota, regime especial, descrição, o provedor e o que a cidade pede), `certificate`, `syncedAt`, `available` e `missing` (`cnpj`, `legalName`, `email`, `address`, `municipalRegistration`, `nationalCode`, `city`, `prefectureCredentials`, `certificate`, `certificateExpired`) |
| `PUT /platform/fiscal/settings` | os campos enviados; o CNPJ só muda sem certificado; passar a produção pede `confirmProduction`; envia a empresa e a NFS-e à ACBr |
| `PUT /platform/fiscal/certificate` | multipart `file` (.pfx/.p12) e `password`: vai à ACBr, que devolve os dados; de outro CNPJ → `422 file`; `DELETE` remove (`204`) |
| `GET /platform/fiscal-documents?status=&companyId=&invoiceId=` | paginada, mais novas primeiro: as NFS-e das faturas, com `companyId`; `GET /platform/fiscal-documents/{id}`, `POST .../refresh`, `POST .../cancel` (`{ reason, code }`, como no 13.2) e `GET .../pdf` e `/xml` |
| `POST /platform/invoices/{id}/due-date` | `{ dueAt }` (no futuro): novo vencimento; a situação é recalculada (sai de `past_due`/`read_only`) |
| `GET /platform/plans` | todos os planos, ativos primeiro, com `companies` (assinaturas não canceladas) |
| `POST /platform/plans` | `{ code, name, description, price, maxUsers, maxStores, maxFiscalDocuments, active, public, isDefault, sortOrder }` → `201`; `code` em `[a-z0-9_-]`; limites nulos = sem limite; o padrão é ativo e público e tira a marca do anterior; código repetido → `409 duplicate` |
| `PUT /platform/plans/{id}` | o plano inteiro; não se apaga plano (desativa); o padrão só deixa de ser marcando outro (`422 isDefault`); o preço novo vale a partir da próxima fatura |
| `POST /platform/companies/{id}/block` | `{ reason }` (1 a 500): `status=suspended`, as sessões da empresa acabam; ninguém entra (`403 company_blocked` no signin; `403 membership_inactive` nas rotas); empresa cancelada → `409 company_cancelled` |
| `POST /platform/companies/{id}/unblock` | volta a `active` |
| `GET /platform/users?q=&blocked=` | contas de usuário de todas as empresas, paginada; `companies` é o número de vínculos; `mfaEnabled`; `socialLoginEnabled`, `socialLoginDisabledAt`, `socialLoginDisabledBy`, `socialProviders` |
| `GET /platform/users/{id}` | mais `sessions` (abertas) e `memberships` (`companyId, tradeName, companyStatus, status, roles`) |
| `POST /platform/users/{id}/block` | `{ reason }`: a conta não entra em nenhuma empresa (`403 account_blocked` no signin, só com a senha certa) e as sessões acabam |
| `POST /platform/users/{id}/unblock` | desbloqueia |
| `POST /platform/users/{id}/signout` | encerra todas as sessões, sem bloquear |
| `POST /platform/users/{id}/reset-mfa` | `{ reason }`: emergência, desliga a verificação em duas etapas do usuário (02 §5.6); as sessões acabam e ele recebe e-mail; desativada → `409 mfa_disabled` |
| `POST /platform/users/{id}/disable-social-login` | `{ reason }`: a pedido do usuário, desliga o login com Google e Apple (02 §5.7), desvincula as contas, encerra as sessões e manda e-mail; auditoria `user.social_login_disabled`; já desligado → `409 social_login_disabled` |
| `POST /platform/users/{id}/enable-social-login` | `{ reason }`: religa (também o que um proprietário desligou); auditoria `user.social_login_enabled`; ligado → `409 social_login_enabled` |
| `GET /platform/accounts` | as contas da plataforma (lista simples) |
| `POST /platform/accounts` | `{ email, name, password }` → `201`, um operador; e-mail repetido → `409 email_already_registered` |
| `PUT /platform/accounts/{id}` | `{ name }` |
| `POST /platform/accounts/{id}/block` | as sessões acabam; a própria conta → `409 self`; o último operador ativo → `409 last_operator` |
| `POST /platform/accounts/{id}/unblock` | desbloqueia e destrava as tentativas |
| `POST /platform/accounts/{id}/reset-mfa` | tira o segundo fator e encerra as sessões; o próximo login faz o `setup` |
| `GET /platform/audit?accountId=&targetType=&targetId=` | paginada, mais nova primeiro: `action` (`signin`, `mfa.enabled`, `mfa.reset`, `password.changed`, `company.blocked`, `company.unblocked`, `user.blocked`, `user.unblocked`, `user.signed_out`, `user.mfa_reset`, `account.created`, `account.updated`, `account.blocked`, `account.unblocked`, `plan.created`, `plan.updated`, `subscription.plan_changed`, `subscription.trial_extended`, `subscription.discount_changed`, `credit.granted`, `invoice.refunded`, `invoice.marked_paid`, `invoice.due_changed`, `fiscal.settings_updated`, `fiscal.certificate_uploaded`, `fiscal.certificate_removed`, `fiscal.invoice_nfse_issued`, `fiscal.invoice_nfse_cancelled`, `support.ticket_opened`, `support.ticket_replied`, `support.ticket_closed`), `targetType`, `targetId`, `data`, `ip`, quem (`accountName`, `accountEmail`) |

## 15. Suporte (`/v1/support` e `/v1/platform/support`)

Os chamados da empresa com a equipe de suporte (os operadores da plataforma). Um chamado é da
empresa e de um usuário dela: o usuário vê os seus; quem tem `support.manage` (dono e
administrador) vê e responde todos os da empresa. Outro chamado, ou de outra empresa → `404`. As
rotas da empresa gravam mesmo com a empresa somente leitura (quem não pagou ainda pede ajuda) e
pedem o vínculo ativo (`403 membership_inactive`).

```
waiting_support ──(o suporte responde)──▶ waiting_user ──(a empresa responde)──▶ waiting_support
        qualquer ──(o operador encerra)──▶ closed ──(resposta em até 7 dias, ou do suporte)──▶ reaberto
```

- **Mensagem:** `body` (1 a 10.000 caracteres) e até **5 arquivos** (imagens JPEG, PNG, GIF ou
  WebP, ou PDF, pelo conteúdo) somando **10 MB**: o limite de uma requisição (`MAX_BODY_BYTES`,
  11 MB) com o envelope. Em JSON, ou `multipart/form-data` com os arquivos na parte `files` (uma
  por arquivo) e os outros campos como texto. Mais de 5 → `422 files`; acima de 10 MB →
  `422 files`; vazio → `422 files[i]`; outro tipo → `415 unsupported_media_type`; o S3 fora →
  `503 storage_unavailable` (nada é gravado). Os arquivos ficam em
  `{empresa}/support/{chamado}/{id}/{nome}` (apagados com a empresa) e são lidos por links
  assinados (`S3_PRESIGN_TTL_SECONDS`), mesmo com `S3_PUBLIC_BASE_URL`.
- **Abrir:** `subject` (1 a 200) e `category` (`question`, `problem`, `billing`, `suggestion`).
- **Encerrado:** a resposta da empresa até 7 dias depois (`reopenUntil`) reabre o chamado; depois,
  `409 ticket_closed` (um chamado novo). A resposta do suporte reabre sempre.
- **E-mails:** à equipe (`SUPPORT_EMAIL`; vazio, nenhum) quando um chamado é aberto
  (`support_opened`) ou o usuário responde (`support_user_reply`), com o link do admin; ao
  usuário quando o suporte responde (`support_reply`), abre um chamado para ele
  (`support_created`) ou encerra (`support_closed`), com o link do app.
- **Número:** global e sequencial (`#42`), para citar ao suporte.

| Rota | Observações |
|------|-------------|
| `GET /support/tickets?status=&q=&mine=` | paginada, última atividade primeiro; `status` é um, ou `open` (todos menos `closed`); `q` busca no assunto ou pelo número; `mine=true` deixa só os do usuário a quem tem `support.manage`. Itens: `id, number, companyId, companyName, user {id, name, email} (nulo se a conta foi excluída), subject, category, status, openedBy (user/operator), lastAuthor, lastMessageAt, messageCount, createdAt, closedAt, reopenUntil` |
| `POST /support/tickets` | `{ subject, category, body }` e os arquivos → `201` com o chamado e as mensagens; espera o suporte |
| `GET /support/tickets/{id}` | o chamado com `messages` (`id, author, authorName, body, createdAt, attachments [{ id, fileName, contentType, size, url }]`), a mais antiga primeiro |
| `POST /support/tickets/{id}/messages` | `{ body }` e os arquivos → `201` com o chamado; volta a esperar o suporte |
| `GET /platform/support/tickets?status=&companyId=&category=&q=` | os chamados de todas as empresas; `q` busca no assunto, no nome ou CNPJ da empresa, ou pelo número |
| `POST /platform/support/tickets` | `{ companyId, userId, subject, category, body }` e os arquivos: abre para um usuário da empresa (`422 userId` se não for), esperando o usuário |
| `GET /platform/support/tickets/{id}` | o chamado com as mensagens |
| `POST /platform/support/tickets/{id}/messages` | `{ body }` e os arquivos: espera o usuário (reaberto, se estava encerrado) |
| `GET/POST /platform/partners`, `GET/PUT /platform/partners/{id}` | parceiros (operador): cadastro com `kind`, `referralCode` (vazio: gerado), `commissionPercent`, `commissionMonths`, `status`; código repetido → `409 referral_code_taken` (10 §3.5.1) |
| `GET /platform/partners/{id}/companies`, `/commissions?unpaid=`, `/payouts`; `POST /platform/partners/{id}/payouts` | empresas, comissões e repasses do parceiro; o repasse quita o saldo (`409 nothing_to_pay`) |
| `PUT /platform/companies/{id}/partner` | `{ partnerId \| null }`: liga (só parceiro ativo), troca ou tira; auditado |
| `GET /platform/dashboard?month=AAAA-MM` | os indicadores do painel: empresas por situação, MRR, receita do mês, cadastros, conversão do teste, cancelamentos, inadimplência (10 §4.2.1) |
| `GET /platform/reports/{name}?from=&to=&format=csv` | `revenue`, `mrr`, `plans`, `partners`, `overdue`, `cancellations`: colunas, linhas e totais, ou o CSV; desconhecido → `404`; mais de 36 meses → `422` |
| `GET /platform/partner`, `/partner/companies`, `/partner/commissions`, `/partner/payouts` | o portal da conta de parceiro (papel `partner`); as outras rotas → `403` |
| `POST /platform/support/tickets/{id}/close` | encerra; já encerrado → `409 ticket_closed` |

As escritas do operador vão para a auditoria (`support.ticket_opened`, `support.ticket_replied`,
`support.ticket_closed`, alvo `support_ticket`).


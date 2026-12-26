# ERP, mobile e desktop • operações adicionais

Segunda rodada da [auditoria de clientes](AUDITORIA-CLIENTES.md), revisão `d214b024`. Acrescentar `/v1` aos caminhos. A coluna HTTP mostra os códigos de sucesso declarados no [OpenAPI do Core](src/Decisao.Core.Api/Infrastructure/Http/openapi.json). Os links apontam para exemplos de consumo. As operações da primeira rodada permanecem na matriz inicial.

As ausências nas tabelas abaixo pertencem à revisão original. Consulte a [cobertura atual](AUDITORIA-CLIENTES.md#verificação-das-operações). As divergências históricas de baixas, estorno e edição com resposta 204 tiveram [correções e verificações posteriores](AUDITORIA-CLIENTES.md).

## Cobrança

| Operação | Estado | HTTP | Chamada |
|---|---|---|---|
| `GET /billing/access` | Ausente | — | [Web](../frontend/src/components/erp/subscription-banner.tsx#L154) |
| `POST /billing/annual-seats` | Ausente | — | [Web](../frontend/src/pages/settings/annual-seats.tsx) |
| `GET /billing/annual-seats/history` | Ausente | — | [Web](../frontend/src/pages/settings/annual-seat-history.tsx) |
| `GET /billing/annual-seats/quote` | Ausente | — | [Web](../frontend/src/pages/settings/billing-page.tsx#L388) |
| `GET /billing/invoices` | Presente | 200 | [Web](../frontend/src/pages/settings/billing-page.tsx#L266) |
| `GET /billing/invoices/{id}/checkout` | Presente | 200 | [Web](../frontend/src/pages/settings/invoice-payment.tsx#L166) |
| `POST /billing/invoices/{id}/payments` | Presente | 200 | [Web](../frontend/src/pages/settings/invoice-payment.tsx#L196) |
| `GET /billing/plans` | Presente | 200 | [Web](../frontend/src/pages/settings/billing-page.tsx#L440) |
| `GET /billing/refund-reviews` | Ausente | — | [Web](../frontend/src/pages/settings/refund-reviews.tsx#L20) |
| `GET /billing/subscription` | Presente | 200 | [Web](../frontend/src/components/erp/subscription-banner.tsx#L80) |
| `PUT /billing/subscription/plan` | Presente | 200 | [Web](../frontend/src/pages/settings/billing-page.tsx#L461) |

## Vendas e caixa

| Operação | Estado | HTTP | Chamada |
|---|---|---|---|
| `GET /cash-sessions` | Presente | 200 | [Web](../frontend/src/pages/finance/cash-page.tsx#L312) |
| `GET /cash-sessions/current` | Presente | 200 | [Web](../frontend/src/pages/sales/cash.tsx#L27), [Mobile](../mobile/src/api/sales.ts#L46) |
| `POST /cash-sessions/open` | Presente | 201 | [Web](../frontend/src/pages/sales/cash.tsx#L55), [Mobile](../mobile/src/screens/OpenCash.tsx#L33), [Desktop](../desktop/src/Decisao.Desktop.Core/Sales/Sale.cs#L345) |
| `GET /cash-sessions/{id}` | Presente | 200 | [Web](../frontend/src/pages/finance/cash-page.tsx#L398) |
| `POST /cash-sessions/{id}/close` | Presente | 200 | [Web](../frontend/src/pages/finance/cash-page.tsx#L133), [Mobile](../mobile/src/screens/CashSession.tsx#L61) |
| `GET /cash-sessions/{id}/summary` | Presente | 200 | [Web](../frontend/src/pages/finance/cash-page.tsx#L45), [Mobile](../mobile/src/screens/CashSession.tsx#L50) |
| `POST /cash-sessions/{id}/supply` | Presente | 200 | [Web](../frontend/src/pages/finance/cash-page.tsx), [Mobile](../mobile/src/screens/CashSession.tsx) |
| `POST /cash-sessions/{id}/withdrawal` | Presente | 200 | [Web](../frontend/src/pages/finance/cash-page.tsx), [Mobile](../mobile/src/screens/CashSession.tsx) |
| `GET /sales-orders` | Presente | 200 | [Web](../frontend/src/pages/sales/sales-page.tsx#L149) |
| `POST /sales-orders/calculate` | Presente | 200 | [Web](../frontend/src/pages/sales/sale-draft.ts#L208), [Mobile](../mobile/src/api/sales.ts#L106) |
| `DELETE /sales-orders/{id}` | Presente | 204 | [Web](../frontend/src/pages/sales/sale-page.tsx#L256) |
| `GET /sales-orders/{id}` | Presente | 200 | [Web](../frontend/src/pages/sales/sale-form-page.tsx#L76) |
| `PUT /sales-orders/{id}` | Presente | 201, 204 | [Web](../frontend/src/pages/sales/sale-form-page.tsx#L125) |
| `POST /sales-orders/{id}/cancel` | Presente | 200 | [Web](../frontend/src/pages/sales/sale-page.tsx) |
| `POST /sales-orders/{id}/complete` | Presente | 200 | [Web](../frontend/src/pages/sales/sale-page.tsx#L124) |
| `POST /sales-orders/{id}/confirm` | Presente | 200 | [Web](../frontend/src/pages/sales/sale-page.tsx) |
| `POST /sales-orders/{id}/duplicate` | Presente | 201 | [Web](../frontend/src/pages/sales/sale-page.tsx#L132) |
| `GET /sales-orders/{id}/print` | Presente | 200 | [Web](../frontend/src/pages/sales/sale-done.tsx#L58), [Mobile](../mobile/src/api/sales.ts#L116) |
| `POST /sales-orders/{id}/quote` | Presente | 200 | [Web](../frontend/src/pages/sales/sale-page.tsx) |
| `GET /sales-orders/{id}/returns` | Ausente | — | [Web](../frontend/src/pages/sales/sale-returns.tsx) |
| `POST /sales-orders/{id}/returns` | Ausente | — | [Web](../frontend/src/pages/sales/sale-returns.tsx) |

## Cadastros e utilitários

| Operação | Estado | HTTP | Chamada |
|---|---|---|---|
| `GET /contract-templates` | Presente | 200 | [Web](../frontend/src/api/contracts.ts#L48) |
| `POST /contract-templates` | Presente | 201 | [Web](../frontend/src/pages/settings/contracts-page.tsx#L135) |
| `GET /contract-templates/defaults` | Presente | 200 | [Web](../frontend/src/api/contracts.ts#L57) |
| `DELETE /contract-templates/{id}` | Presente | 204 | [Web](../frontend/src/pages/settings/contracts-page.tsx#L143) |
| `PUT /contract-templates/{id}` | Presente | 201, 204 | [Web](../frontend/src/pages/settings/contracts-page.tsx#L135) |
| `GET /partners` | Presente | 200 | [Web](../frontend/src/components/erp/pickers.tsx#L200), [Mobile](../mobile/src/api/sales.ts#L84) |
| `DELETE /partners/{id}` | Presente | 204 | [Web](../frontend/src/pages/registry/partners/partner-page.tsx#L73) |
| `GET /partners/{id}` | Presente | 200 | [Web](../frontend/src/pages/registry/partners/partner-form-page.tsx#L348) |
| `PUT /partners/{id}` | Presente | 201, 204 | [Web](../frontend/src/pages/registry/partners/partner-form-page.tsx#L188) |
| `GET /partners/{id}/summary` | Presente | 200 | [Web](../frontend/src/pages/registry/partners/partner-page.tsx#L56) |
| `POST /product-categories` | Presente | 201 | [Web](../frontend/src/pages/registry/categories/categories-page.tsx#L87) |
| `GET /product-categories/tree` | Presente | 200 | [Web](../frontend/src/api/registers.ts#L48) |
| `DELETE /product-categories/{id}` | Presente | 204 | [Web](../frontend/src/pages/registry/categories/categories-page.tsx#L245) |
| `GET /product-categories/{id}` | Presente | 200 | [Mobile](../mobile/src/screens/ProductDetail.tsx#L53) |
| `PUT /product-categories/{id}` | Presente | 201, 204 | [Web](../frontend/src/pages/registry/categories/categories-page.tsx#L87) |
| `GET /products` | Presente | 200 | [Web](../frontend/src/api/stock.tsx#L199), [Mobile](../mobile/src/api/stock.ts#L32) |
| `POST /products` | Presente | 201 | [Web](../frontend/src/pages/registry/products/product-page.tsx#L80) |
| `GET /products/lookup` | Presente | 200 | [Web](../frontend/src/components/erp/pickers.tsx#L85), [Mobile](../mobile/src/api/stock.ts#L69) |
| `DELETE /products/{id}` | Presente | 204 | [Web](../frontend/src/pages/registry/products/product-page.tsx#L302) |
| `GET /products/{id}` | Presente | 200 | [Web](../frontend/src/api/lots.ts#L91), [Mobile](../mobile/src/api/stock.ts#L93) |
| `PUT /products/{id}` | Presente | 201, 204 | [Web](../frontend/src/pages/registry/products/product-page.tsx#L80) |
| `DELETE /products/{id}/image` | Presente | 204 | [Web](../frontend/src/pages/registry/products/product-images.tsx#L44) |
| `PUT /products/{id}/image` | Presente | 200 | [Web](../frontend/src/pages/registry/products/product-images.tsx#L28) |
| `GET /products/{id}/images` | Presente | 200 | [Web](../frontend/src/pages/registry/products/product-images.tsx#L90), [Mobile](../mobile/src/api/stock.ts#L98) |
| `POST /products/{id}/images` | Presente | 201 | [Web](../frontend/src/pages/registry/products/product-images.tsx#L106) |
| `PUT /products/{id}/images/order` | Presente | 200 | [Web](../frontend/src/pages/registry/products/product-images.tsx#L117) |
| `DELETE /products/{id}/images/{imageId}` | Presente | 204 | [Web](../frontend/src/pages/registry/products/product-images.tsx#L133) |
| `GET /products/{id}/movements` | Presente | 200 | [Mobile](../mobile/src/api/stock.ts#L121) |
| `GET /products/{id}/stock` | Presente | 200 | [Web](../frontend/src/pages/registry/products/product-page.tsx#L231), [Mobile](../mobile/src/api/stock.ts#L111) |
| `GET /utils/service-codes` | Presente | 200 | [Web](../frontend/src/components/erp/service-code-field.tsx#L48) |
| `GET /utils/service-codes/{code}` | Presente | 200 | [Web](../frontend/src/components/erp/service-code-field.tsx#L35) |

## Financeiro

| Operação | Estado | HTTP | Chamada |
|---|---|---|---|
| `POST /cost-centers` | Presente | 201 | [Web](../frontend/src/pages/registry/finance-registers.tsx#L317) |
| `PUT /cost-centers/{id}` | Presente | 201, 204 | [Web](../frontend/src/pages/registry/finance-registers.tsx#L317) |
| `GET /financial-accounts` | Presente | 200 | [Web](../frontend/src/pages/sales/cash.tsx#L44), [Mobile](../mobile/src/api/sales.ts#L63), [Desktop](../desktop/src/Decisao.Desktop.Core/Sales/Sale.cs#L327) |
| `POST /financial-accounts` | Presente | 201 | [Web](../frontend/src/pages/registry/finance-registers.tsx#L121) |
| `PUT /financial-accounts/{id}` | Presente | 201, 204 | [Web](../frontend/src/pages/registry/finance-registers.tsx#L121) |
| `GET /financial-accounts/{id}/statement` | Presente | 200 | [Web](../frontend/src/pages/finance/accounts-page.tsx#L204) |
| `GET /financial-categories` | Presente | 200 | [Web](../frontend/src/pages/settings/registers.tsx#L1207) |
| `GET /financial-installments` | Presente | 200 | [Web](../frontend/src/pages/finance/installments-page.tsx#L168) |
| `POST /financial-installments/settle-batch` | Divergente | 200 | [Web](../frontend/src/pages/finance/batch-settlement.tsx#L84) |
| `POST /financial-installments/{id}/settle` | Divergente | 200 | [Web](../frontend/src/pages/finance/settle-dialog.tsx#L99) |
| `POST /financial-titles` | Presente | 201 | [Web](../frontend/src/pages/finance/title-form-page.tsx#L162) |
| `DELETE /financial-titles/{id}` | Presente | 204 | [Web](../frontend/src/pages/finance/title-page.tsx#L90) |
| `GET /financial-titles/{id}` | Presente | 200 | [Web](../frontend/src/pages/finance/title-form-page.tsx#L126) |
| `PUT /financial-titles/{id}` | Divergente | 201, 204 | [Web](../frontend/src/pages/finance/title-form-page.tsx#L162) |
| `POST /financial-titles/{id}/cancel` | Presente | 200 | [Web](../frontend/src/pages/finance/title-page.tsx#L79) |
| `GET /financial-transactions` | Presente | 200 | [Web](../frontend/src/pages/finance/cash-page.tsx#L244) |
| `POST /financial-transactions` | Presente | 201 | [Web](../frontend/src/pages/finance/accounts-page.tsx#L43) |
| `POST /financial-transactions/{id}/reverse` | Divergente | 200 | [Web](../frontend/src/pages/finance/accounts-page.tsx#L230) |
| `GET /financial-transfers` | Presente | 200 | [Web](../frontend/src/pages/finance/transfers-page.tsx#L167) |
| `POST /financial-transfers` | Presente | 201 | [Web](../frontend/src/pages/finance/transfers-page.tsx#L33) |
| `DELETE /financial-transfers/{id}` | Presente | 204 | [Web](../frontend/src/pages/finance/transfers-page.tsx#L138) |
| `GET /payment-methods` | Presente | 200 | [Mobile](../mobile/src/api/sales.ts#L28) |
| `GET /payment-terms` | Presente | 200 | [Web](../frontend/src/pages/registry/partners/partner-form-page.tsx#L137), [Mobile](../mobile/src/screens/Payment.tsx#L106) |

## Suporte, painel e relatórios

| Operação | Estado | HTTP | Chamada |
|---|---|---|---|
| `GET /dashboard/sales-chart` | Presente | 200 | [Web](../frontend/src/pages/dashboard/dashboard-page.tsx#L100) |
| `GET /dashboard/summary` | Presente | 200 | [Web](../frontend/src/layouts/app/components/notifications-sheet.tsx#L30) |
| `GET /reports` | Presente | 200 | [Web](../frontend/src/api/reports.ts#L132) |
| `GET /reports/{id}` | Divergente | 200 | [Web](../frontend/src/pages/reports/report-page.tsx#L317) |
| `GET /support/tickets` | Presente | 200 | [Web](../frontend/src/pages/support/support-pages.tsx#L95) |
| `POST /support/tickets` | Presente | 201 | [Web](../frontend/src/pages/support/support-pages.tsx#L168) |
| `GET /support/tickets/{id}` | Presente | 200 | [Web](../frontend/src/pages/support/support-pages.tsx#L291) |
| `POST /support/tickets/{id}/messages` | Presente | 201 | [Web](../frontend/src/pages/support/support-pages.tsx#L297) |

## Fiscal

| Operação | Estado | HTTP | Chamada |
|---|---|---|---|
| `GET /fiscal-documents` | Presente | 200 | [Web](../frontend/src/pages/fiscal/fiscal-document-card.tsx#L426) |
| `GET /fiscal-documents/{id}` | Presente | 200 | [Web](../frontend/src/pages/fiscal/fiscal-document-card.tsx#L90) |
| `POST /fiscal-documents/{id}/cancel` | Presente | 200 | [Web](../frontend/src/pages/fiscal/fiscal-document-card.tsx#L161) |
| `POST /fiscal-documents/{id}/correction` | Presente | 200 | [Web](../frontend/src/pages/fiscal/fiscal-document-card.tsx#L115) |
| `POST /fiscal-documents/{id}/email` | Presente | 204 | [Web](../frontend/src/pages/fiscal/fiscal-document-card.tsx#L187) |
| `POST /fiscal-documents/{id}/refresh` | Presente | 200 | [Web](../frontend/src/pages/fiscal/fiscal-document-card.tsx#L126), [Mobile](../mobile/src/components/erp/NfceCard.tsx#L50) |
| `DELETE /fiscal/certificate` | Presente | 204 | [Web](../frontend/src/pages/settings/fiscal-page.tsx#L269) |
| `PUT /fiscal/certificate` | Presente | 200 | [Web](../frontend/src/pages/settings/fiscal-page.tsx#L179) |
| `GET /fiscal/inutilizations` | Presente | 200 | [Web](../frontend/src/pages/fiscal/inutilizations-sheet.tsx#L35) |
| `POST /fiscal/inutilizations` | Presente | 201 | [Web](../frontend/src/pages/fiscal/inutilizations-sheet.tsx#L40) |
| `GET /fiscal/nfce-stations` | Presente | 200 | [Web](../frontend/src/pages/settings/fiscal-page.tsx#L654) |
| `PUT /fiscal/prefecture-credentials` | Presente | 200 | [Web](../frontend/src/pages/settings/fiscal-page.tsx#L320) |
| `GET /fiscal/settings` | Presente | 200 | [Web](../frontend/src/layouts/app/components/notifications-sheet.tsx#L39) |
| `PUT /fiscal/settings` | Presente | 200 | [Web](../frontend/src/pages/settings/fiscal-page.tsx#L382) |

## Estoque e inventário

| Operação | Estado | HTTP | Chamada |
|---|---|---|---|
| `GET /inventory-counts` | Presente | 200 | [Web](../frontend/src/pages/reports/report-page.tsx#L102) |
| `POST /inventory-counts` | Presente | 201 | [Web](../frontend/src/pages/inventory/counts-page.tsx) |
| `POST /inventory-counts/blind` | Ausente | — | [Web](../frontend/src/pages/inventory/counts-page.tsx) |
| `GET /inventory-counts/{id}` | Presente | 200 | [Web](../frontend/src/pages/inventory/counts-page.tsx#L211) |
| `POST /inventory-counts/{id}/approve` | Ausente | — | [Web](../frontend/src/pages/inventory/counts-page.tsx) |
| `POST /inventory-counts/{id}/cancel` | Presente | 200 | [Web](../frontend/src/pages/inventory/counts-page.tsx#L352) |
| `POST /inventory-counts/{id}/close` | Presente | 200 | [Web](../frontend/src/pages/inventory/counts-page.tsx) |
| `PUT /inventory-counts/{id}/items` | Presente | 200 | [Web](../frontend/src/pages/inventory/counts-page.tsx#L237) |
| `POST /inventory-counts/{id}/recount` | Ausente | — | [Web](../frontend/src/pages/inventory/counts-page.tsx) |
| `POST /inventory-counts/{id}/start` | Presente | 200 | [Web](../frontend/src/pages/inventory/counts-page.tsx) |
| `POST /inventory-counts/{id}/submit` | Ausente | — | [Web](../frontend/src/pages/inventory/counts-page.tsx) |
| `POST /stock/adjustments` | Presente | 201 | [Web](../frontend/src/pages/inventory/adjustment-page.tsx) |
| `GET /stock/balances` | Presente | 200 | [Web](../frontend/src/pages/inventory/adjustment-page.tsx#L57), [Mobile](../mobile/src/api/stock.ts#L48) |
| `GET /stock/lots` | Presente | 200 | [Web](../frontend/src/api/lots.ts#L104), [Mobile](../mobile/src/api/lots.ts#L19), [Desktop](../desktop/src/Decisao.Desktop.Core/Stock/Lots.cs#L174) |
| `GET /stock/lots/{id}/trace` | Presente | 200 | [Web](../frontend/src/api/lots.ts#L119), [Mobile](../mobile/src/api/lots.ts#L50), [Desktop](../desktop/src/Decisao.Desktop.Core/Stock/Lots.cs#L193) |
| `GET /stock/movements` | Presente | 200 | [Web](../frontend/src/pages/inventory/movements-page.tsx#L143) |
| `POST /stock/movements/{id}/reverse` | Presente | 200 | [Web](../frontend/src/pages/inventory/movements-page.tsx#L62) |
| `GET /stock/reservations` | Ausente | — | [Web](../frontend/src/pages/inventory/pending-stock-actions.tsx#L72) |
| `POST /stock/reservations/{id}/consume` | Ausente | — | [Web](../frontend/src/pages/inventory/pending-stock-actions.tsx) |
| `GET /stock/transfers` | Presente | 200 | [Web](../frontend/src/pages/inventory/transfers-page.tsx#L75) |
| `POST /stock/transfers` | Presente | 201 | [Web](../frontend/src/pages/inventory/transfers-page.tsx#L141) |
| `DELETE /stock/transfers/{id}` | Presente | 204 | [Web](../frontend/src/pages/inventory/transfers-page.tsx#L314) |
| `GET /stock/transfers/{id}` | Presente | 200 | [Web](../frontend/src/pages/inventory/transfers-page.tsx#L117) |
| `PUT /stock/transfers/{id}` | Divergente | 201, 204 | [Web](../frontend/src/pages/inventory/transfers-page.tsx#L141) |
| `POST /stock/transfers/{id}/cancel` | Presente | 200 | [Web](../frontend/src/pages/inventory/transfers-page.tsx#L299) |
| `POST /stock/transfers/{id}/complete` | Presente | 200 | [Web](../frontend/src/pages/inventory/transfers-page.tsx) |
| `POST /stock/transfers/{id}/dispatch` | Ausente | — | [Web](../frontend/src/pages/inventory/transfers-page.tsx) |
| `POST /stock/transfers/{id}/loss` | Ausente | — | [Web](../frontend/src/pages/inventory/transfers-page.tsx) |
| `POST /stock/transfers/{id}/receive` | Ausente | — | [Web](../frontend/src/pages/inventory/transfers-page.tsx) |
| `GET /warehouses` | Presente | 200 | [Web](../frontend/src/api/stock.tsx#L154) |

## Compras

| Operação | Estado | HTTP | Chamada |
|---|---|---|---|
| `GET /purchase-orders` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchases-page.tsx) |
| `POST /purchase-orders` | Presente | 201 | [Web](../frontend/src/pages/purchasing/purchase-form-page.tsx) |
| `DELETE /purchase-orders/{id}` | Presente | 204 | [Web](../frontend/src/pages/purchasing/purchase-page.tsx) |
| `GET /purchase-orders/{id}` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchase-page.tsx#L75) |
| `PUT /purchase-orders/{id}` | Divergente | 201, 204 | [Web](../frontend/src/pages/purchasing/purchase-form-page.tsx) |
| `POST /purchase-orders/{id}/cancel` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchase-page.tsx) |
| `GET /purchase-orders/{id}/print` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchase-print-page.tsx#L136) |
| `POST /purchase-orders/{id}/receive` | Presente | 201 | [Web](../frontend/src/pages/purchasing/purchase-page.tsx) |
| `POST /purchase-orders/{id}/send` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchase-page.tsx) |
| `GET /purchase-receipts` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchase-page.tsx#L70) |
| `POST /purchase-receipts` | Presente | 201 | [Web](../frontend/src/pages/purchasing/purchase-form-page.tsx) |
| `POST /purchase-receipts/import-nfe` | Presente | 200, 201 | [Web](../frontend/src/api/nfe-import.ts#L9) |
| `POST /purchase-receipts/nfe-by-key` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchase-import-page.tsx#L71) |
| `POST /purchase-receipts/parse-nfe-xml` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchase-import-page.tsx#L66) |
| `DELETE /purchase-receipts/{id}` | Presente | 204 | [Web](../frontend/src/pages/purchasing/purchase-page.tsx) |
| `GET /purchase-receipts/{id}` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchase-page.tsx) |
| `PUT /purchase-receipts/{id}` | Divergente | 201, 204 | [Web](../frontend/src/pages/purchasing/purchase-form-page.tsx) |
| `POST /purchase-receipts/{id}/cancel` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchase-page.tsx) |
| `POST /purchase-receipts/{id}/confirm` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchase-page.tsx) |
| `POST /purchase-receipts/{id}/return-item` | Presente | 200 | [Web](../frontend/src/pages/purchasing/purchase-page.tsx) |

## Ordens de serviço

| Operação | Estado | HTTP | Chamada |
|---|---|---|---|
| `GET /service-order-questions` | Presente | 200 | [Web](../frontend/src/api/service-orders.ts#L165), [Mobile](../mobile/src/api/serviceOrders.ts#L149) |
| `GET /service-orders` | Presente | 200 | [Mobile](../mobile/src/api/serviceOrders.ts#L50), [Web](../frontend/src/pages/service-orders/service-orders-page.tsx#L125) |
| `GET /service-orders/board` | Presente | 200 | [Web](../frontend/src/pages/service-orders/board-page.tsx#L93) |
| `GET /service-orders/{id}` | Presente | 200 | [Web](../frontend/src/pages/service-orders/service-order-form-page.tsx#L80), [Mobile](../mobile/src/api/serviceOrders.ts#L69) |
| `PUT /service-orders/{id}` | Presente | 201, 204 | [Web](../frontend/src/pages/service-orders/service-order-form-page.tsx#L115) |
| `POST /service-orders/{id}/approval` | Presente | 200 | [Web](../frontend/src/pages/service-orders/service-order-dialogs.tsx) |
| `POST /service-orders/{id}/assign` | Presente | 200 | [Web](../frontend/src/pages/service-orders/service-order-dialogs.tsx) |
| `GET /service-orders/{id}/attachments` | Presente | 200 | [Web](../frontend/src/pages/service-orders/service-order-extras.tsx#L232), [Mobile](../mobile/src/api/serviceOrders.ts#L92) |
| `POST /service-orders/{id}/attachments` | Presente | 201 | [Web](../frontend/src/pages/service-orders/service-order-extras.tsx#L213) |
| `DELETE /service-orders/{id}/attachments/{attachmentId}` | Presente | 204 | [Web](../frontend/src/pages/service-orders/service-order-extras.tsx#L255), [Mobile](../mobile/src/screens/ServiceOrderDetail.tsx#L80) |
| `POST /service-orders/{id}/cancel` | Presente | 200 | [Web](../frontend/src/pages/service-orders/service-order-page.tsx#L138) |
| `POST /service-orders/{id}/complete` | Presente | 200 | [Mobile](../mobile/src/screens/ServiceOrderComplete.tsx#L34), [Web](../frontend/src/pages/service-orders/service-order-dialogs.tsx) |
| `POST /service-orders/{id}/deliver` | Presente | 200 | [Mobile](../mobile/src/screens/ServiceOrderDeliver.tsx#L76), [Web](../frontend/src/pages/service-orders/service-order-dialogs.tsx) |
| `PUT /service-orders/{id}/items` | Presente | 200 | [Mobile](../mobile/src/screens/ServiceOrderItems.tsx#L92) |
| `GET /service-orders/{id}/print` | Presente | 200 | [Web](../frontend/src/pages/service-orders/service-order-print-page.tsx#L60), [Mobile](../mobile/src/api/serviceOrders.ts#L160) |
| `POST /service-orders/{id}/status` | Presente | 200 | [Web](../frontend/src/pages/service-orders/board-page.tsx#L109) |

# Admin, identidade e empresas • operações adicionais

Segunda rodada da [auditoria de clientes](AUDITORIA-CLIENTES.md), revisão `d214b024`. Acrescentar `/v1` aos caminhos. A coluna HTTP mostra os códigos de sucesso declarados no [OpenAPI do Core](src/Decisao.Core.Api/Infrastructure/Http/openapi.json). Os links apontam para exemplos de consumo. As operações da primeira rodada permanecem na matriz inicial.

## Admin

Em 26/12/2026, a [listagem do Admin](../admin/src/pages/Companies.tsx#L96) foi conferida com a [consulta no Core](src/Decisao.Core.Api/Features/Platform/Companies/ListCompanies.cs). A página e o total combinam busca, estado da empresa, estado da assinatura e parceiro. A busca inclui o e-mail cadastrado na empresa.

| Operação | Estado | HTTP | Chamada |
|---|---|---|---|
| `GET /platform/accounts` | Presente | 200 | [Admin](../admin/src/pages/Audit.tsx#L82) |
| `POST /platform/accounts` | Presente | 201 | [Admin](../admin/src/pages/Operators.tsx#L190) |
| `POST /platform/accounts/{id}/block` | Presente | 200 | [Admin](../admin/src/pages/Operators.tsx) |
| `POST /platform/accounts/{id}/reset-mfa` | Presente | 200 | [Admin](../admin/src/pages/Operators.tsx) |
| `POST /platform/accounts/{id}/unblock` | Presente | 200 | [Admin](../admin/src/pages/Operators.tsx) |
| `GET /platform/auth/me` | Presente | 200 | [Admin](../admin/src/auth.tsx#L51) |
| `PUT /platform/auth/password` | Presente | 204 | [Admin](../admin/src/pages/MyAccount.tsx#L25) |
| `GET /platform/companies` | Presente | 200 | [Admin](../admin/src/pages/Companies.tsx#L96) |
| `GET /platform/companies/{id}` | Presente | 200 | [Admin](../admin/src/pages/Companies.tsx#L164) |
| `POST /platform/companies/{id}/block` | Presente | 200 | [Admin](../admin/src/pages/Companies.tsx#L264) |
| `POST /platform/companies/{id}/credits` | Presente | 200 | [Admin](../admin/src/pages/SubscriptionSection.tsx#L158) |
| `GET /platform/companies/{id}/group` | Presente | 200 | [Admin](../admin/src/pages/CompanyGroup.tsx) |
| `POST /platform/companies/{id}/group` | Presente | 201 | [Admin](../admin/src/pages/CompanyGroup.tsx) |
| `PUT /platform/companies/{id}/partner` | Presente | 204 | [Admin](../admin/src/pages/Partners.tsx#L595) |
| `PUT /platform/companies/{id}/subscription/discount` | Presente | 200 | [Admin](../admin/src/pages/SubscriptionSection.tsx#L143) |
| `POST /platform/companies/{id}/subscription/plan` | Presente | 200 | [Admin](../admin/src/pages/SubscriptionSection.tsx#L175) |
| `POST /platform/companies/{id}/subscription/trial` | Presente | 200 | [Admin](../admin/src/pages/SubscriptionSection.tsx#L230) |
| `POST /platform/companies/{id}/unblock` | Presente | 200 | [Admin](../admin/src/pages/Companies.tsx#L275) |
| `GET /platform/contacts` | Presente | 200 | [Admin](../admin/src/pages/Contacts.tsx#L166) |
| `GET /platform/contacts/{id}` | Presente | 200 | [Admin](../admin/src/pages/Contacts.tsx#L238) |
| `POST /platform/contacts/{id}/close` | Presente | 200 | [Admin](../admin/src/pages/Contacts.tsx#L429) |
| `POST /platform/contacts/{id}/reopen` | Presente | 200 | [Admin](../admin/src/pages/Contacts.tsx#L267) |
| `POST /platform/contacts/{id}/replies` | Presente | 201 | [Admin](../admin/src/pages/Contacts.tsx#L253) |
| `GET /platform/dashboard` | Presente | 200 | [Admin](../admin/src/pages/Dashboard.tsx#L46) |
| `GET /platform/fiscal-documents` | Presente | 200 | [Admin](../admin/src/pages/Fiscal.tsx#L470) |
| `GET /platform/fiscal-documents/{id}` | Presente | 200 | [Admin](../admin/src/pages/Fiscal.tsx#L523) |
| `POST /platform/fiscal-documents/{id}/cancel` | Presente | 200 | [Admin](../admin/src/pages/Fiscal.tsx#L610) |
| `POST /platform/fiscal-documents/{id}/refresh` | Presente | 200 | [Admin](../admin/src/pages/Fiscal.tsx#L582) |
| `GET /platform/fiscal/settings` | Presente | 200 | [Admin](../admin/src/pages/Fiscal.tsx#L183) |
| `PUT /platform/fiscal/settings` | Presente | 200 | [Admin](../admin/src/pages/Fiscal.tsx#L207) |
| `GET /platform/invoices` | Presente | 200 | [Admin](../admin/src/pages/Invoices.tsx#L131) |
| `GET /platform/invoices/{id}` | Presente | 200 | [Admin](../admin/src/pages/Invoices.tsx#L188) |
| `POST /platform/invoices/{id}/due-date` | Presente | 200 | [Admin](../admin/src/pages/Invoices.tsx#L335) |
| `POST /platform/invoices/{id}/mark-paid` | Presente | 200 | [Admin](../admin/src/pages/Invoices.tsx#L325) |
| `POST /platform/invoices/{id}/nfse` | Presente | 202 | [Admin](../admin/src/pages/Invoices.tsx#L281) |
| `POST /platform/invoices/{id}/refund` | Presente | 200 | [Admin](../admin/src/pages/Invoices.tsx#L315) |
| `GET /platform/partner` | Presente | 200 | [Admin](../admin/src/pages/Partners.tsx#L552) |
| `GET /platform/partners` | Presente | 200 | [Admin](../admin/src/pages/Partners.tsx#L129) |
| `POST /platform/partners` | Presente | 201 | [Admin](../admin/src/pages/Partners.tsx#L211) |
| `GET /platform/partners/{id}` | Presente | 200 | [Admin](../admin/src/pages/Partners.tsx#L432) |
| `PUT /platform/partners/{id}` | Presente | 200 | [Admin](../admin/src/pages/Partners.tsx#L211) |
| `GET /platform/plans` | Presente | 200 | [Admin](../admin/src/pages/Plans.tsx#L53) |
| `POST /platform/plans` | Presente | 201 | [Admin](../admin/src/pages/Plans.tsx#L183) |
| `PUT /platform/plans/{id}` | Presente | 200 | [Admin](../admin/src/pages/Plans.tsx#L182) |
| `GET /platform/reports/{name}` | Presente | 200 | [Admin](../admin/src/pages/Reports.tsx) |
| `GET /platform/support/tickets` | Presente | 200 | [Admin](../admin/src/pages/Support.tsx#L174) |
| `POST /platform/support/tickets` | Presente | 201 | [Admin](../admin/src/pages/Support.tsx#L320) |
| `GET /platform/support/tickets/{id}` | Presente | 200 | [Admin](../admin/src/pages/Support.tsx#L444) |
| `POST /platform/support/tickets/{id}/close` | Presente | 200 | [Admin](../admin/src/pages/Support.tsx#L540) |
| `POST /platform/support/tickets/{id}/messages` | Presente | 201 | [Admin](../admin/src/pages/Support.tsx#L457) |
| `GET /platform/users` | Presente | 200 | [Admin](../admin/src/pages/Users.tsx#L86) |
| `GET /platform/users/{id}` | Presente | 200 | [Admin](../admin/src/pages/Users.tsx#L134) |
| `POST /platform/users/{id}/block` | Presente | 200 | [Admin](../admin/src/pages/Users.tsx#L241) |
| `POST /platform/users/{id}/disable-social-login` | Presente | 200 | [Admin](../admin/src/pages/Users.tsx#L289) |
| `POST /platform/users/{id}/enable-social-login` | Presente | 200 | [Admin](../admin/src/pages/Users.tsx#L301) |
| `POST /platform/users/{id}/reset-mfa` | Presente | 200 | [Admin](../admin/src/pages/Users.tsx#L276) |
| `POST /platform/users/{id}/signout` | Presente | 200 | [Admin](../admin/src/pages/Users.tsx#L263) |
| `POST /platform/users/{id}/unblock` | Presente | 200 | [Admin](../admin/src/pages/Users.tsx#L252) |

## Identidade e empresas

| Operação | Estado | HTTP | Chamada |
|---|---|---|---|
| `DELETE /auth/me/avatar` | Presente | 204 | [Web](../frontend/src/pages/account/account-pages.tsx#L75) |
| `PUT /auth/me/avatar` | Presente | 200 | [Web](../frontend/src/pages/account/account-pages.tsx#L58) |
| `GET /auth/mfa` | Presente | 200 | [Web](../frontend/src/pages/account/two-factor-card.tsx#L280) |
| `POST /auth/mfa/disable` | Presente | 204 | [Web](../frontend/src/pages/account/two-factor-card.tsx#L213) |
| `POST /auth/mfa/enable` | Presente | 200 | [Web](../frontend/src/pages/account/two-factor-card.tsx#L127) |
| `POST /auth/mfa/recovery-codes` | Presente | 200 | [Web](../frontend/src/pages/account/two-factor-card.tsx#L212) |
| `POST /auth/mfa/setup` | Presente | 200 | [Web](../frontend/src/pages/account/two-factor-card.tsx#L124) |
| `GET /auth/sessions` | Presente | 200 | [Web](../frontend/src/pages/account/account-pages.tsx#L279), [Mobile](../mobile/src/screens/Sessions.tsx#L26) |
| `DELETE /auth/sessions/{familyId}` | Presente | 204 | [Web](../frontend/src/pages/account/account-pages.tsx#L289), [Mobile](../mobile/src/screens/Sessions.tsx#L29) |
| `GET /auth/social` | Presente | 200 | [Web](../frontend/src/pages/account/social-login-card.tsx#L29) |
| `POST /auth/social/link` | Presente | 200 | [Web](../frontend/src/pages/account/social-login-card.tsx#L33) |
| `DELETE /auth/social/{provider}` | Presente | 200 | [Web](../frontend/src/pages/account/social-login-card.tsx#L52) |
| `POST /auth/verify-approval` | Presente | 200 | [Web](../frontend/src/components/erp/discount-approval.tsx#L31) |
| `GET /companies` | Presente | 200 | [Web](../frontend/src/pages/settings/company-group.tsx#L43), [Mobile](../mobile/src/screens/CompanyManager.tsx#L17) |
| `POST /companies` | Presente | 201 | [Web](../frontend/src/pages/settings/company-group.tsx#L52), [Mobile](../mobile/src/screens/CompanyManager.tsx#L50) |
| `GET /companies/current` | Presente | 200 | [Web](../frontend/src/pages/settings/company-page.tsx#L434) |
| `PUT /companies/current` | Presente | 200 | [Web](../frontend/src/pages/settings/company-page.tsx#L255) |
| `DELETE /companies/current/logo` | Presente | 204 | [Web](../frontend/src/pages/settings/company-page.tsx#L190) |
| `PUT /companies/current/logo` | Presente | 200 | [Web](../frontend/src/pages/settings/company-page.tsx#L176) |
| `GET /companies/current/settings` | Presente | 200 | [Web](../frontend/src/api/company-settings.ts#L29) |
| `PUT /companies/current/settings` | Presente | 200 | [Web](../frontend/src/pages/settings/company-rules.tsx#L72) |
| `GET /permissions` | Presente | 200 | [Web](../frontend/src/pages/settings/roles-page.tsx#L89) |
| `POST /roles` | Presente | 201 | [Web](../frontend/src/pages/settings/roles-page.tsx#L218) |
| `PUT /roles/{id}` | Presente | 201, 204 | [Web](../frontend/src/pages/settings/roles-page.tsx#L217) |
| `GET /stores` | Presente | 200 | [Web](../frontend/src/providers/store-provider.tsx#L39), [Mobile](../mobile/src/hooks/useStore.tsx#L42), [Desktop](../desktop/src/Decisao.Desktop.Core/Session.cs#L154) |
| `DELETE /sync/devices/{id}` | Presente | 204 | [Web](../frontend/src/pages/users/users-page.tsx#L515) |
| `GET /users` | Presente | 200 | [Web](../frontend/src/components/erp/audit-timeline.tsx#L33), [Mobile](../mobile/src/api/serviceOrders.ts#L125) |
| `GET /users/invitations` | Presente | 200 | [Web](../frontend/src/pages/users/users-page.tsx#L994) |
| `POST /users/invitations` | Presente | 201 | [Web](../frontend/src/pages/users/users-page.tsx#L262) |
| `DELETE /users/invitations/{id}` | Presente | 204 | [Web](../frontend/src/pages/users/users-page.tsx#L863) |
| `POST /users/invitations/{id}/resend` | Presente | 200 | [Web](../frontend/src/pages/users/users-page.tsx#L848) |
| `PUT /users/{id}` | Presente | 200 | [Web](../frontend/src/pages/users/users-page.tsx#L389) |
| `POST /users/{id}/disable-social-login` | Presente | 200 | [Web](../frontend/src/pages/users/users-page.tsx#L627) |
| `POST /users/{id}/enable-social-login` | Presente | 200 | [Web](../frontend/src/pages/users/users-page.tsx#L640) |
| `POST /users/{id}/reset-mfa` | Presente | 200 | [Web](../frontend/src/pages/users/users-page.tsx#L610) |

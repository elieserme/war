# decisao.net Core API (ASP.NET Core 10 Native AOT)

Porte da API Go (`../api`) para **C# / ASP.NET Core 10 Native AOT**, com stack zero-reflexão e emissão fiscal local (sem chamadas à ACBr HTTP API).

## Arquitetura

| Projeto | Compilação | Responsabilidade |
|---------|------------|------------------|
| `src/Decisao.Core.Api` | **Native AOT (`PublishAot=true`)** | Host HTTP (`CreateSlimBuilder` + Minimal APIs), PostgreSQL (`NpgsqlDataSource`), `DbDataReader` / `Dapper.AOT`, `System.Text.Json` Source Gen, `AddValidation()` (.NET 10), `Microsoft.AspNetCore.OpenApi` + `Scalar.AspNetCore`, `[LoggerMessage]`, `Riok.Mapperly`, `Microsoft.Extensions.Http.Resilience` (Polly v8), `OpenAC.Net.NFSe` + `OpenAC.Net.NFSe.Nacional`, `PDFsharp 6.x`. |
| `src/Decisao.Core.FiscalWorker` | **JIT isolado (`PublishAot=false`)** | Worker local de NF-e (modelo 55) e NFC-e (modelo 65) usando `Unimake.DFe` via HTTP loopback/interno protegido por `X-Fiscal-Worker-Secret`, preservando o binário principal 100% Native AOT sem warnings IL2xxx/IL3xxx de `XmlSerializer`/reflexão. |
| `tests/Decisao.Core.Api.Tests` | xUnit | Testes unitários da fundação (verificação `atlas.sum`, CNPJ numérico/alfanumérico, Argon2id/BCrypt, JWT RS256, AES-GCM Sealer, filtros SQL, paginação `Link`, Mapperly, JSON AOT, catálogo municipal NFS-e). |

## Schema e Migrations

`Decisao.Core.Api` embute diretamente `../api/db/prelude.sql`, `../api/db/migrations/*.sql` e `../api/db/migrations/atlas.sum`, validando o checksum SHA-256 `atlas.sum` e aplicando migrations sob `pg_advisory_lock(1000)` na subida (`MIGRATE_AT_START=true`).

## Comandos

```bash
# Build da solução inteira
dotnet build Decisao.Core.slnx

# Testes
dotnet test Decisao.Core.slnx

# Publish Native AOT (Release) — validar ausência de warnings IL2xxx/IL3xxx
dotnet publish src/Decisao.Core.Api/Decisao.Core.Api.csproj -c Release -r linux-x64

# Publish do Worker Fiscal JIT
dotnet publish src/Decisao.Core.FiscalWorker/Decisao.Core.FiscalWorker.csproj -c Release
```

## Progresso do Porte (vs `./api`)

- [x] **Fase 1 — Fundação AOT & Cadastros Base**
  - [x] Host `CreateSlimBuilder()`, Kestrel limits, CORS, headers de segurança, `X-Request-Id`, `application/problem+json`
  - [x] `NpgsqlDataSource`, transações com `TenantWriteSlots`, `audit_revision` / `audit_record`
  - [x] `MigrationRunner` compatível com Atlas (`prelude.sql` + `atlas.sum`)
  - [x] Segurança AOT: JWT RS256 puro BCL + cache, Argon2id PHC + BCrypt legado, AES-256-GCM `SecretSealer`, validação CNPJ alfanumérico/CPF/UUIDv7
  - [x] Motor CRUD genérico zero-reflexão (`GET /`, `/count`, `/{id}`, `POST /`, `PUT /{id}`, `DELETE /{id}`, `/revisions`, `/trash`, `/{id}/restore`, paginação `Link` + `X-Total-Count`, filtros + `?q=` `search_text` + `?sort=`)
  - [x] OpenAPI (`/openapi/v1.json`) + Scalar (`/docs`) + Health (`/health`, `/health/live`, `/health/ready`)
  - [x] Auth (`/v1/auth/signup`, `signin`, `refresh`, `signout`, `me`, `change-password`, `switch-tenant`, `sessions`, `/v1/companies/current`) + Seeder + Catálogo de 173 permissões
  - [x] Users (`/v1/users`, `/v1/roles`, `/v1/permissions` via `Dapper.AOT`)
  - [x] Cadastros Base (`/v1/colors`, `/v1/units`, `/v1/brands` + modelos, `/v1/stores`, `/v1/warehouses`, `/v1/product-categories` + `/tree`, `/v1/payment-methods`, `/v1/payment-terms`, `/v1/cost-centers`, `/v1/financial-categories`, `/v1/financial-accounts`)
  - [x] Camada Fiscal Local (`/v1/fiscal/status`, `settings`, `certificate`, `cities/{ibge}`, `danfse/preview` com PDFsharp 6.x) + `OpenAC.Net.NFSe` / `OpenAC.Net.NFSe.Nacional` + `Decisao.Core.FiscalWorker` (`Unimake.DFe` + Polly v8)
- [x] **Fase 2 — Cadastros Avançados, Storage & Estoque**
  - [x] Storage AOT zero-reflexão (`MemoryFileStorage` + `S3SigV4FileStorage` AWS SigV4 puro BCL) e `ImageService` (PNG/JPEG/WebP)
  - [x] Parceiros (`/v1/partners` CRUD + endereços/contatos + `/lookup` + `/{id}/summary`)
  - [x] Produtos (`/v1/products` CRUD + `products.view_cost` + GTIN + `/lookup` + `/bulk-price` + imagem principal + galeria)
  - [x] Estoque atômico (`StockService` com lock determinístico anti-deadlock, custo médio ponderado 4 casas, reservas/estornos)
  - [x] Rotas de Estoque (`/v1/stock/balances`, `/v1/stock/movements`, `/v1/stock/adjustments`, `/v1/stock/movements/{id}/reverse`, `/v1/stock/lots/*`, `/v1/products/{id}/stock`, `/v1/products/{id}/movements`)
  - [x] Transferências (`/v1/stock/transfers` + `complete` + `cancel`) e Inventários (`/v1/inventory-counts` + `start` + `items` + `close` + `cancel`)
- [x] **Fase 3 — Operacional (Compras, Vendas & PDV, Ordens de Serviço e Contratos)**
  - [x] `FinanceLedgerService` (lançamentos atômicos, bloqueio de saldo, títulos a pagar/receber e parcelas)
  - [x] Compras: `/v1/purchase-orders` (`PC-`, `send`, `cancel`, `receive`) e `/v1/purchase-receipts` (`REC-`, rateio de frete/custos, `confirm` com entrada em estoque + atualização de custos + geração de contas a pagar, `cancel` com estorno)
  - [x] Vendas & PDV: `/v1/sales-orders` (`PV-`/`ORC-`, `quote`, `confirm` com reserva de estoque, `complete` com baixa de estoque + lançamentos/taxas/recebíveis, `cancel`, `duplicate`) e `/v1/cash-sessions` (`current`, `open`, `withdrawal`, `supply`, `summary`, `close` com ajuste de sobra/falta)
  - [x] Ordens de Serviço: `/v1/service-orders` (`OS-`, `board` Kanban, `assign`, `status`, `approval`, `complete`, `deliver`, `cancel`, equipamentos/itens/respostas) e `/v1/service-order-questions`
  - [x] Contratos: `/v1/contract-templates` + `/defaults` com validação de placeholders `{{...}}` e renderização
- [x] **Fase 4 — Financeiro Completo, Dashboard, Relatórios & Utilitários**
  - [x] Financeiro: extrato de conta (`/v1/financial-accounts/{id}/statement`), árvore de categorias (`/v1/financial-categories/tree`), títulos (`/v1/financial-titles` + `cancel`), parcelas (`/v1/financial-installments` + `settle` + `settle-batch`), lançamentos (`/v1/financial-transactions` + `reverse`) e transferências (`/v1/financial-transfers`)
  - [x] Dashboard: `/v1/dashboard/summary` e `/v1/dashboard/sales-chart` (UTC-3 `America/Sao_Paulo`, `day|week|month`)
  - [x] Relatórios: `/v1/reports` + `/v1/reports/{id}` em `json`, `csv` (UTF-8 BOM Excel pt-BR) e `pdf` (PDFsharp 6.x tabular em memória)
  - [x] Utilitários: `/v1/utils/cep/{cep}`, `/v1/utils/cnpj/{cnpj}`, `/v1/utils/ibge/cities`, `/v1/utils/banks` (Polly v8 + cache) e `/v1/enums`
- [x] **Fase 5 — Fiscal Completo, Sync, Suporte, Billing, Plataforma & Jobs**
  - [x] Worker Fiscal Local (`Decisao.Core.FiscalWorker` + `Unimake.DFe`): `/internal/nfe/status`, `/internal/nfe/emit` (NF-e 55 / NFC-e 65), `/internal/nfe/cancel` (110111), `/internal/nfe/cce` (110110), `/internal/nfe/inutilizar`
  - [x] Documentos & Eventos Fiscais: `/v1/fiscal/documents` (lista, detalhe, `/xml`, `/pdf` DANFE/DANFSe PDFsharp 6.x), `/v1/sales-orders/{id}/nfe`, `/v1/sales-orders/{id}/nfce`, `/v1/service-orders/{id}/nfse` (`OpenAC.Net.NFSe` local), `/cancel`, `/cce`, `/v1/fiscal/inutilizacoes`, `/v1/fiscal/events`, cofre de certificado A1 selado (AES-256-GCM) em `IFileStorage`
  - [x] Sync & Dispositivos: `/v1/sync/bootstrap`, `/v1/sync/changes`, `/v1/sync/events` (SSE tempo real com `SyncEventHub` + heartbeat), `/v1/sync/devices`
  - [x] Suporte, Contato, Billing & Plataforma: `/v1/support/tickets` + mensagens/fechamento, `/v1/contact` público, `/v1/billing/plans`, `/v1/billing/subscription`, `/v1/billing/invoices`, `/v1/platform/auth/signin`, `/v1/platform/companies` (`suspend`/`activate`), `/v1/platform/plans`
  - [x] Background Jobs (`ApiBackgroundJobs`): `PeriodicTimer` + PostgreSQL `pg_try_advisory_lock` (expiração de orçamentos, limpeza de tokens/sessões expirados, monitoramento de vencimento de certificados A1)

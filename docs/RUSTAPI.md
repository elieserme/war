# Decisão ERP — API em Rust (`./backend`)

Documentação técnica de arquitetura, decisões de projeto, escopo implementado e guia operacional da reescrita da API REST do **Decisão ERP** em Rust, localizada em `./backend`.

---

## 1. Visão Geral

A API em Rust (`decisao-backend`, binário `decisao`) implementa **paridade 1:1 de especificação REST** com a API legada em Go (`./api`), preservando contratos de rotas, status HTTP, cabeçalhos, regras de negócio, modelos JSON e mensagens em português do Brasil (`pt-BR`), de modo que os clientes existentes (`frontend`, `admin`, `mobile`) possam operar sem quebras de contrato.

### Garantias de contrato mantidas

- **Formato de erro**: RFC 7807 (`Content-Type: application/problem+json`) com `type`, `title`, `status`, `detail`, `code`, `instance`, `requestId` e lista `errors` (`422 Unprocessable Entity` para validação).
- **Convenções JSON**: propriedades em `camelCase`; valores monetários e quantidades (`rust_decimal::Decimal`) serializados como **string** para evitar perda de precisão em JavaScript/Dart.
- **Identificadores**: UUIDv7 monotônico (`core::ids::new_id`), ordenável cronologicamente.
- **Datas e horários**: instantes em UTC ISO-8601 (`DateTime<Utc>`); datas civis, vencimentos, agrupamentos diários e agendamentos no fuso `America/Sao_Paulo` (BRT, UTC-3).
- **Paginação**: query `page` (0-indexed) e `size` (1..=100), com cabeçalhos `X-Total-Count` e `Link` (`first`, `prev`, `next`, `last`).
- **Documentação OpenAPI**: especificação OpenAPI 3 gerada via `utoipa` em `GET /openapi/v1.json` e interface interativa **Scalar** em `GET /docs`.

---

## 2. Decisões Arquiteturais e Diferenças em Relação à API Go

As decisões abaixo foram definidas explicitamente para simplificar operação, segurança de borda e evolução futura da infraestrutura:

| Tema | API Go (`./api`) | API Rust (`./backend`) | Motivo / Impacto |
| :--- | :--- | :--- | :--- |
| **Multi-tenancy** | `tenant_id` + PostgreSQL RLS (`db/security.sql` + role `decisao_tenant`) | **Apenas coluna discriminadora `tenant_id` (sem RLS)** | Simplifica o pool de conexões e migrations; todas as consultas em tabelas multi-tenant filtram explicitamente por `tenant_id` extraído do JWT validado. |
| **TLS e Borda (Cloudflare)** | Reverse proxy / Caddy + validação de `API_DOMAIN` | **HTTPS nativo (`tokio-rustls` + `aws-lc-rs`) + Cloudflare Authenticated Origin Pulls (mTLS)** | Elimina proxy extra no compose; conexões externas exigem certificado de cliente assinado pela CA da Cloudflare (`TLS_CLIENT_CA_FILE`). Conexões via loopback (`127.0.0.1` / `::1`) são isentas de mTLS para permitir o `HEALTHCHECK` do container. |
| **Domínio e Rate Limit** | Validação de `API_DOMAIN` + rate limiter em memória na API | **Omitidos na API** | Gerenciados na borda pela Cloudflare (WAF / Rate Limiting Rules / DNS). |
| **Docker Compose de Produção** | API + Postgres + Caddy/Redis/Storage | **Apenas 2 serviços: `database` (PostgreSQL 18) + `api` (Rust)** | `RustFS` foi removido do `docker-compose.prod.yml`. O armazenamento de arquivos/imagens utiliza um serviço S3-compatível externo (Cloudflare R2, AWS S3 ou RustFS dedicado) via variáveis `S3_*`. *(O compose de desenvolvimento local `backend/docker-compose.yml` ainda inclui RustFS para conveniência.)* |
| **Emissão Fiscal (NF-e / NFS-e)** | Integração direta com ACBr API (`ACBR_*`) | **Sem chamadas à ACBr API** | Outro sistema de emissão fiscal será adotado. Variáveis `ACBR_*` foram removidas; configurações locais, credenciais de prefeitura seladas, documentos/eventos já salvos e downloads de PDF/XML funcionam normalmente. Ações dependentes da ACBr retornam `503 Service Unavailable` (`code: "fiscal_unavailable"`, `available: false`). |
| **Geração de PDF (Relatórios)** | Biblioteca Go de PDF | **Renderizador PDF 1.4 em Rust puro** (`src/routes/reports/pdf.rs`) | Sem dependências nativas/C, binário enxuto e determinístico, suporte a acentuação Windows-1252 (`pt-BR`) e paginação automática. |
| **Hash de Senhas** | Argon2id (e compatibilidade bcrypt) | **Argon2id + verificação legada bcrypt** | Permite migração sem atrito de bases existentes; senhas verificadas com bcrypt continuam aceitas. |

---

## 3. Stack Tecnológica (`backend/Cargo.toml`)

- **Web & Runtime**: `axum 0.8` (`macros`, `multipart`), `tokio 1` (`full`), `tower 0.5`, `tower-http 0.6` (`cors`, `compression-gzip`, `trace`, `limit`, `set-header`), `hyper 1` / `hyper-util 0.1`
- **TLS / mTLS**: `tokio-rustls 0.26`, `rustls 0.23` (`aws-lc-rs`, `tls12`), `rustls-pemfile 2`
- **Banco de Dados**: `sqlx 0.8` (`runtime-tokio`, `tls-rustls`, `postgres`, `uuid`, `chrono`, `rust_decimal`, `migrate`, `json`)
- **Serialização & Tipos**: `serde 1`, `serde_json 1`, `rust_decimal 1` (`serde-with-str`), `uuid 1` (`v7`, `serde`), `chrono 0.4` (`serde`)
- **OpenAPI**: `utoipa 5` (`axum_extras`, `chrono`, `uuid`, `decimal`), `utoipa-scalar 0.3` (`axum`)
- **HTTP Externo**: `reqwest 0.12` (`json`, `rustls-tls`, sem OpenSSL) — usado para S3 SigV4, BrasilAPI, ViaCEP, IBGE, Mercado Pago e Expo Push
- **Segurança & Cripto**: `jsonwebtoken 9` (RS256), `argon2 0.5`, `bcrypt 0.17`, `aes-gcm 0.10`, `sha2 0.10`, `sha1 0.10` (TOTP RFC 6238), `hmac 0.12`, `data-encoding 2`, `base64 0.22`, `rand 0.8`
- **Validação, Imagens & E-mail**: `validator 0.19`, `regex 1`, `image 0.25` (`jpeg`, `png`, `webp`), `lettre 0.11` (`tokio1-rustls-tls`, `smtp-transport`)
- **Observabilidade & Erros**: `thiserror 2`, `anyhow 1`, `tracing 0.1`, `tracing-subscriber 0.3` (`env-filter`, `json`), `dotenvy 0.15`

---

## 4. Estrutura do Diretório `./backend`

```text
backend/
├── Cargo.toml
├── Dockerfile                          # Multi-stage rust:1-bookworm -> debian:bookworm-slim (UID 1654)
├── docker-compose.yml                  # Desenvolvimento local (Postgres 18 + RustFS + API HTTP)
├── docker-compose.prod.yml             # Produção (APENAS Postgres 18 + API HTTPS/mTLS)
├── .env.prod.example                   # Modelo completo de variáveis de produção
├── mise.toml                           # Versão de toolchain local
├── migrations/
│   ├── 20261214000001_prelude.sql      # Extensões (pg_trgm, unaccent) e public.search_text
│   └── 20261214000002_schema.sql       # Schema completo do ERP (global + tabelas multi-tenant)
└── src/
    ├── main.rs                         # Entrypoint HTTP/HTTPS, CLI platform-operator e jobs em background
    ├── lib.rs                          # AppState, OpenAPI ApiDoc, build_router, CORS, headers e testes
    ├── catalog/
    │   ├── mod.rs                      # Catálogo de permissões e sincronização na tabela public.permission
    │   ├── enums.rs                    # Todos os enums expostos em /v1/enums
    │   ├── service_codes.rs            # Busca de códigos LC 116 (servicecodes.json embarcado)
    │   └── servicecodes.json
    ├── core/
    │   ├── audit.rs                    # Auditoria por tenant (audit_revision/audit_record), plataforma e NOTIFY decisao_changes
    │   ├── auth.rs                     # Extractors Caller / PlatformCaller, AccessCache + LISTEN/NOTIFY
    │   ├── billing_limits.rs           # Verificação de escrita permitida e limites do plano (usuários/lojas)
    │   ├── company_settings.rs         # Tipagem e defaults de company.settings (JSONB)
    │   ├── config.rs                   # Leitura/validação de env vars (Settings)
    │   ├── crypto.rs                   # Argon2id/bcrypt, TOTP, recovery codes, AES-256-GCM Sealer, política de senha
    │   ├── error.rs                    # AppError -> RFC 7807, ValidationErrors, X-Request-Id middleware
    │   ├── ids.rs                      # UUIDv7 monotônico, CPF/CNPJ (incl. CNPJ alfanumérico), GTIN, BRL, slugify
    │   ├── jwt.rs                      # Emissão e validação RS256 (usuário, MFA, aprovação de gerente, plataforma)
    │   ├── mail.rs                     # Outbox transacional (email_outbox) + envio SMTP/Mock com backoff
    │   ├── pagination.rs               # PageQuery, PageResponse, Link/X-Total-Count, search_pattern
    │   ├── retention.rs                # Retenção de empresas inativas, limpeza horária e expiração de orçamentos
    │   ├── storage.rs                  # Storage (S3 SigV4 com ListObjectsV2/delete_prefix e Memory) + Images (1600px + thumb 320px)
    │   └── tls.rs                      # Servidor Axum/Hyper com TLS 1.2/1.3 e mTLS condicional (loopback isento)
    └── routes/
        ├── health.rs                   # /health, /health/live, /health/ready
        ├── utils.rs                    # CEP, CNPJ, municípios IBGE, bancos, códigos de serviço, enums
        ├── contact.rs                  # Formulário público de contato (com honeypot) + gestão na plataforma
        ├── auth/                       # Signup, signin, refresh, signout, MFA, perfil, empresa, seeder inicial
        ├── users/                      # Membros, convites, papéis customizados e permissões
        ├── registers/                  # Lojas, unidades, marcas/modelos, cores, depósitos, categorias, pagamentos, produtos, parceiros
        ├── stock/                      # Saldos, kardex/movimentações, ajustes, estornos, transferências e inventários
        ├── finance/                    # Centros de custo, contas, extrato, categorias/DRE, transferências, títulos, parcelas, baixas e transações
        ├── purchases/                  # Pedidos de compra (cálculo, impressão) e recebimentos (estoque + custo médio + contas a pagar)
        ├── sales/                      # Pedidos de venda/orçamentos/PDV, encargos, sessões de caixa, impressão + valor por extenso
        ├── contracts/                  # Modelos de contrato padrão e customizados + renderização de placeholders
        ├── serviceorders/              # Ordens de serviço, quadro kanban, transições, perguntas, anexos, assinatura e impressão
        ├── syncer/                     # Sync incremental (/v1/sync/changes), SSE (/v1/sync/events), dispositivos e Expo Push
        ├── dashboard/                  # Resumo gerencial e gráfico de vendas
        ├── reports/                    # Catálogo e emissão dos 16 relatórios (JSON, CSV seguro, PDF 1.4)
        ├── billing/                    # Planos, assinaturas, faturas, checkout, Mercado Pago e webhook HMAC
        ├── platform/                   # Auth 2FA da plataforma, contas, empresas, usuários, planos, faturas, parceiros, portal parceiro, dashboard e relatórios
        ├── support/                    # Tickets de suporte (empresa e plataforma) com anexos multipart
        └── fiscal/                     # Configurações fiscais locais, credenciais seladas, documentos/eventos salvos e 503 sem ACBr
```

---

## 5. Escopo Funcional Implementado (Marcos 1 a 6)

### Marco 1 — Fundação, Segurança e Saúde
- Migrations SQLx embarcadas no binário (`MIGRATE_AT_START=true`) + sincronização automática de `public.permission`.
- Servidor HTTPS/mTLS com `tokio-rustls` + graceful shutdown com drenagem (`/health/ready` retorna `503 DOWN` durante `SHUTDOWN_DELAY`).
- `GET /health`, `GET /health/live`, `GET /health/ready`.
- `GET /v1/utils/{cep,cnpj,cities,banks,service-codes}`, `GET /v1/enums`.
- `POST /v1/contact` (público com proteção honeypot) e gestão pelo admin em `/v1/platform/contacts*`.

### Marco 2 — Autenticação, Empresa, Usuários e Cadastros Base
- **Auth (`/v1/auth/*`)**: signup (cria usuário + empresa + assinatura trial + seeder inicial de loja/depósito/categorias/meios de pagamento/papéis), signin, rotação de refresh token com detecção de reuso por família, logout, troca de empresa (`switch-tenant`), sessões ativas, recuperação/redefinição/alteração de senha, MFA TOTP completo + códigos de recuperação, verificação de aprovação de gerente (`verify-approval`), perfil/avatar, convites públicos e aceite.
- **Empresa (`/v1/company*`)**: dados cadastrais, upload/remoção de logo (redimensionamento + strip EXIF + thumbnail), configurações JSONB.
- **Usuários & Papéis (`/v1/users*`, `/v1/invitations*`, `/v1/roles*`, `/v1/permissions`)**: gestão de membros, bloqueio de edição do último owner, reset de MFA, convites com reenvio/revogação, CRUD de papéis com lixeira/restauração/revisões.
- **Cadastros (`/v1/stores*`, `/v1/units*`, `/v1/brands*`, `/v1/colors*`, `/v1/warehouses*`, `/v1/categories*`, `/v1/payment-methods*`, `/v1/payment-terms*`, `/v1/products*`, `/v1/partners*`)**: CRUD completo com soft-delete/lixeira, restauração, revisões de auditoria, busca normalizada, árvore de categorias, galeria ordenada de imagens de produtos, reajuste de preços em massa (`bulk-price`), resumo financeiro/comercial do parceiro (`partners/{id}/summary`).

### Marco 3 — Estoque e Financeiro
- **Estoque (`/v1/stock/*`, `/v1/stock-transfers*`, `/v1/inventory-counts*`)**: saldos por depósito, kardex de movimentações, ajustes manuais com recálculo de custo médio ponderado, estorno de movimentação, transferências entre depósitos (`complete`/`cancel`) e inventários físicos (`start`/`count`/`close`/`cancel`).
- **Financeiro (`/v1/cost-centers*`, `/v1/financial-accounts*`, `/v1/financial-categories*`, `/v1/financial-transfers*`, `/v1/financial-titles*`, `/v1/financial-installments*`, `/v1/financial-transactions*`)**: plano de contas com árvore e grupos DRE, extrato de conta com saldo acumulado, transferências entre contas, criação de títulos com parcelamento mensal/recorrência, agenda de parcelas, baixa individual e em lote (`settle-batch`), lançamentos avulsos e estorno (`reverse`).

### Marco 4 — Compras, Vendas, Caixa e Contratos
- **Compras (`/v1/purchase-orders*`, `/v1/purchase-receipts*`)**: pedidos de compra (`send`/`cancel`/`receive`/`print`) e recebimentos (`confirm`/`cancel`) com rateio proporcional de frete/custos, atualização de estoque/custo médio/preço de venda e geração automática de contas a pagar.
- **Vendas & PDV (`/v1/sales-orders*`, `/v1/cash-sessions*`)**: cálculo prévio (`calculate`), orçamento (`quote`), confirmação (`confirm`), conclusão (`complete`) com reserva/baixa de estoque, recebimentos/encargos/troco, aprovação de desconto via token de gerente, cancelamento com estorno, revisão de estoque pendente (`review`), duplicação e dados de impressão (`print`, com valor por extenso em `pt-BR`). Sessões de caixa (`open`, `current`, `withdrawal`, `supply`, `summary`, `close`).
- **Contratos (`/v1/contract-templates*`)**: modelos padrão de venda e OS + templates customizados da empresa com validação e preenchimento de placeholders.

### Marco 5 — Ordens de Serviço, Sync/Mobile, Dashboard e Relatórios
- **Ordens de Serviço (`/v1/service-orders*`, `/v1/service-order-questions*`)**: máquina de estados completa (`open` → `diagnosing` → `awaiting_approval` → `approved` → `in_progress` → `awaiting_parts` → `completed` → `delivered` / `cancelled`), quadro kanban (`/board`), substituição de itens e equipamentos, técnico responsável, aprovação, conclusão/entrega gerando venda/financeiro/estoque, captura de assinaturas (cliente/técnico), anexos (fotos/PDF com checksum SHA-256), questionário dinâmico de entrada e impressão (`/print`).
- **Sincronização Offline-First & Push (`/v1/sync/changes`, `/v1/sync/events`, `/v1/sync/devices*`)**: pull incremental com cursor opaco, stream SSE em tempo real alimentado por `LISTEN decisao_changes`, cadastro de dispositivos mobile e worker de push silencioso via **Expo Push** com debounce.
- **Dashboard (`/v1/dashboard/summary`, `/v1/dashboard/sales-chart`)**: indicadores de vendas, OS por status, contas a pagar/receber vencendo, saldos bancários e top produtos.
- **Relatórios (`/v1/reports`, `/v1/reports/{id}`)**: todos os **16 relatórios** do ERP em **JSON**, **CSV** (com neutralização contra CSV/formula injection) e **PDF 1.4** (gerado nativamente em Rust), com semáforo de concorrência (`REPORT_MAX_CONCURRENT`) e limite de linhas (`REPORT_MAX_ROWS`).

### Marco 6 — Cobrança, Plataforma, Suporte, Fiscal Local, Retenção e CLI
- **Cobrança & Mercado Pago (`/v1/billing/*`)**: consulta de assinatura/uso/planos, troca de plano com validação de limites e repricing, faturas, checkout transparente (PIX/cartão), pagamento, confirmação e webhook público `POST /v1/billing/mercadopago/webhook` (validação HMAC-SHA256 + janela de 5 min + idempotência em `payment_event` + estorno automático em pagamento duplicado).
- **Plataforma & Parceiros (`/v1/platform/*`)**: autenticação obrigatória com TOTP (`signin` → `verify`), refresh/signout/me/password, gestão de operadores/parceiros, empresas (detalhe + bloqueio/desbloqueio + plano/trial/desconto/crédito/parceiro), usuários (bloqueio/signout/reset MFA), planos, faturas (reembolso via Mercado Pago, baixa manual, vencimento), parceiros comerciais (empresas, comissões, repasses), **Portal do Parceiro** (`/v1/platform/partner*`), auditoria da plataforma, dashboard executivo e 6 relatórios (`revenue`, `mrr`, `plans`, `partners`, `overdue`, `cancellations` em JSON/CSV).
- **Suporte (`/v1/support/tickets*`, `/v1/platform/support/tickets*`)**: abertura/resposta (JSON ou `multipart/form-data` com até 5 arquivos imagem/PDF), reabertura em até 7 dias após fechamento (`409 ticket_closed`), fechamento pela plataforma, URLs pré-assinadas e notificações via outbox.
- **Fiscal Local sem ACBr (`/v1/fiscal*`, `/v1/fiscal-documents*`, `/v1/fiscal-events*`, `/v1/platform/fiscal*`, `/v1/billing/invoices/{id}/nfse/{pdf|xml}`)**: gestão de configurações fiscais, credenciais de prefeitura criptografadas com AES-256-GCM, consulta de documentos/eventos salvos, envio por e-mail e download de PDF/XML do S3. Todas as rotas que chamavam a ACBr retornam `503 fiscal_unavailable`.
- **Retenção, Jobs e CLI**: exclusão automática de empresas inativas após 2 avisos, limpeza periódica, expiração de orçamentos e comando CLI `platform-operator`.

---

## 6. Segurança, Criptografia e Controle de Concorrência

- **JWT RS256** (`core::jwt`): chaves RSA separadas em disco (`JWT_PRIVATE_KEY_LOCATION` / `JWT_PUBLIC_KEY_LOCATION`), com `iss`, `aud` e propósitos distintos (`access`, `mfa`, `approval`, `platform_access`, `platform_mfa`), impedindo reuso cruzado de tokens.
- **Autenticação & Lockout**: proteção contra força bruta (bloqueio após 5 falhas), semáforo de concorrência para Argon2id (`PASSWORD_HASH_MAX_CONCURRENT`), cabeçalho `Cache-Control: no-store` em `/v1/auth/*` e `/v1/platform/auth/*`.
- **Criptografia em Repouso (`Sealer`)**: AES-256-GCM com chave de 32 bytes (`PLATFORM_TOTP_KEY`) para segredos TOTP e credenciais de prefeitura.
- **Cache Distribuído de Acesso**: `AccessCache` em memória sincronizado entre réplicas via PostgreSQL `LISTEN/NOTIFY`.
- **Headers de Segurança**: `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, `Permissions-Policy: camera=(), microphone=(), geolocation=()`, e `Strict-Transport-Security: max-age=63072000; includeSubDomains` quando TLS está ativo.
- **Processamento de Imagens**: validação de magic bytes (JPEG/PNG/WebP), limite de dimensão de entrada (`8000x8000`), re-encode removendo metadados EXIF, redimensionamento máximo para `1600px` + thumbnail `320px` com semáforo (`IMAGE_MAX_CONCURRENT`).

---

## 7. Jobs em Background e Advisory Locks

Quando `JOBS_ENABLED=true` (padrão), a API executa tarefas coordenadas entre réplicas por advisory locks do PostgreSQL:

| Job / Listener | Frequência / Gatilho | Advisory Lock | Função |
| :--- | :--- | :---: | :--- |
| `listen_access_invalidations` | Contínuo (`LISTEN`) | — | Invalida cache local de acessos quando empresas/usuários/papéis mudam em outra réplica. |
| `listen_changes` | Contínuo (`LISTEN decisao_changes`) | — | Propaga alterações de dados para streams SSE (`/v1/sync/events`) e fila de push. |
| `run_push_worker` | Reativo + debounce | — | Envia notificações silenciosas via Expo Push para dispositivos registrados. |
| `Mailer::flush_pending` | A cada 10 segundos | `FOR UPDATE SKIP LOCKED` | Envia e-mails da `public.email_outbox` com lease de 5 min e backoff exponencial (até 5 tentativas). |
| `run_cleanup_job` | A cada 1 hora | `1_001` | Remove `refresh_token`, `platform_session` e `password_reset_token` expirados/revogados (>7d), expira convites pendentes e limpa `email_outbox` antigos (>30d). |
| `run_retention_job` | A cada 1 hora *(se `TENANT_RETENTION_ENABLED=true`)* | `1_002` | Envia avisos de inatividade em `days - 14` e `days - 7`; exclui empresas inativas >= `TENANT_INACTIVE_DAYS` (poupando pagantes nos últimos 90 dias), registra `company_deletion` e remove `{company_id}/` do S3. |
| `run_billing_job` | A cada 1 hora | `1_003` | Gera faturas antecipadas, atualiza estados (`trialing` → `active` → `past_due` → `read_only`) e dispara avisos de vencimento/atraso. |
| `expire_quotes_job` | A cada 1 hora | `1_004` | Marca orçamentos (`sales_order.status = 'quote'`) vencidos (`valid_until < hoje BRT`) como `expired`. |

---

## 8. Variáveis de Ambiente Principais

Referência completa em `backend/.env.prod.example`:

- **Banco e Servidor**: `PORT` (padrão `8080`), `DATABASE_URL`, `DATABASE_MAX_CONNECTIONS` (`20`), `DATABASE_ACQUISITION_TIMEOUT` (`5S`), `MIGRATE_AT_START` (`true`), `SHUTDOWN_DELAY` (`0S` dev / `5S` prod), `JOBS_ENABLED` (`true`), `LOG_LEVEL` (`info`).
- **JWT**: `JWT_PRIVATE_KEY_LOCATION`, `JWT_PUBLIC_KEY_LOCATION`, `JWT_ISSUER`, `JWT_AUDIENCE`, `ACCESS_TOKEN_TTL_SECONDS`, `REFRESH_TOKEN_TTL_DAYS`.
- **HTTPS + Cloudflare mTLS**: `TLS_CERT_FILE`, `TLS_KEY_FILE`, `TLS_CLIENT_CA_FILE` (certificado Origin Pull CA da Cloudflare).
- **Storage Externo (S3 / Cloudflare R2 / RustFS externo)**: `STORAGE_BACKEND` (`s3` ou `memory`), `S3_ENDPOINT`, `S3_REGION`, `S3_BUCKET`, `S3_ACCESS_KEY_ID`, `S3_SECRET_ACCESS_KEY`, `S3_FORCE_PATH_STYLE`, `S3_PUBLIC_BASE_URL`, `S3_PRESIGN_TTL_SECONDS`, `S3_AUTO_CREATE_BUCKET`.
- **CORS e URLs**: `CORS_ENABLED`, `WEB_URL`, `ADMIN_URL`, `WEBSITE_URL`.
- **Criptografia**: `PLATFORM_TOTP_KEY` (32 bytes em base64 — `openssl rand -base64 32`).
- **E-mail / SMTP**: `MAIL_MOCK`, `MAIL_FROM`, `SUPPORT_EMAIL`, `SMTP_HOST`, `SMTP_PORT`, `SMTP_USERNAME`, `SMTP_PASSWORD`, `SMTP_TLS`.
- **Cobrança & Mercado Pago**: `BILLING_TRIAL_DAYS` (`14`), `BILLING_INVOICE_DAYS_BEFORE` (`5`), `BILLING_GRACE_DAYS` (`7`), `MERCADOPAGO_ACCESS_TOKEN`, `MERCADOPAGO_PUBLIC_KEY`, `MERCADOPAGO_WEBHOOK_SECRET`, `MERCADOPAGO_NOTIFICATION_URL`.
- **Retenção & Limites**: `TENANT_INACTIVE_DAYS` (`90`, mínimo `15`), `TENANT_RETENTION_ENABLED` (`true`), `MAX_UPLOAD_BYTES`, `MAX_BODY_BYTES`, `IMAGE_MAX_CONCURRENT`, `PASSWORD_HASH_MAX_CONCURRENT`, `REPORT_MAX_ROWS`, `REPORT_MAX_CONCURRENT`.
- **Push Mobile & Contato Técnico Fiscal**: `EXPO_PUSH_ACCESS_TOKEN`, `EXPO_PUSH_URL`, `FISCAL_TECH_CNPJ`, `FISCAL_TECH_CONTACT`, `FISCAL_TECH_EMAIL`, `FISCAL_TECH_PHONE`.

---

## 9. Guia Operacional (Dev, Produção e CLI)

### Desenvolvimento local

```bash
# 1. Gerar chaves JWT de desenvolvimento em backend/dev/jwt/
mkdir -p backend/dev/jwt
openssl genrsa -out backend/dev/jwt/jwt-private.pem 2048
openssl rsa -in backend/dev/jwt/jwt-private.pem -pubout -out backend/dev/jwt/jwt-public.pem

# 2. Subir Postgres 18 + RustFS + API (HTTP em http://localhost:8080)
docker compose -f backend/docker-compose.yml up -d --build
```

- OpenAPI JSON: `http://localhost:8080/openapi/v1.json`
- Documentação Scalar: `http://localhost:8080/docs`

### Produção (atrás da Cloudflare)

O `backend/docker-compose.prod.yml` sobe **somente `database` (PostgreSQL 18) e `api` (Rust)**:

```bash
cd backend
cp .env.prod.example .env
# Preencha DB_PASSWORD, PLATFORM_TOTP_KEY, S3_* (Cloudflare R2/S3 externo), SMTP_*, MERCADOPAGO_* e URLs

# Chaves JWT (RS256)
mkdir -p jwt
openssl genrsa -out jwt/private.pem 2048
openssl rsa -in jwt/private.pem -pubout -out jwt/public.pem

# Certificados TLS (Cloudflare Origin Certificate + Origin Pull CA)
mkdir -p tls
# Copie: tls/fullchain.pem, tls/privkey.pem, tls/origin-pull-ca.pem

# Permissões para o usuário não-root da imagem (UID 1654)
sudo chown -R 1654 jwt tls

# Subir em produção (HTTPS + mTLS na porta 443 -> container 8080)
docker compose -f docker-compose.prod.yml up -d --build
```

### Criação do primeiro operador da plataforma (CLI)

O binário `decisao` implementa o subcomando `platform-operator` (com paridade de flags e comportamento com a CLI Go):

```bash
docker compose -f backend/docker-compose.prod.yml exec api \
  decisao platform-operator --email admin@decisao.net --name "Administrador"
```

- Se `PLATFORM_OPERATOR_PASSWORD` não estiver definida no ambiente, uma senha aleatória forte é gerada e exibida uma única vez no terminal.
- O segundo fator (TOTP) é configurado obrigatoriamente no primeiro login (`/v1/platform/auth/signin` → `/v1/platform/auth/verify`).

---

## 10. Verificação, Testes e Próximos Passos

### Estado verificado

Executado em `backend/` via `cargo test`:
- **Compilação**: biblioteca (`decisao-backend`) e binário (`decisao`) compilam com **0 warnings**.
- **Testes**: **22/22 passando**, cobrindo:
  - Router Axum completo, healthcheck `/health/live`, headers de segurança, `X-Request-Id`, `application/problem+json`, honeypot de contato e geração completa do documento OpenAPI (`/openapi/v1.json`) verificando presença das rotas de todos os módulos (Auth, Users, Registers, Stock, Finance, Purchases, Sales, Cash, Contracts, Service Orders, Sync, Dashboard, Reports, Billing, Platform, Support e Fiscal).
  - Criptografia (Argon2id, TOTP, AES-256-GCM `Sealer`, política de senha, recovery codes, JWT de aprovação de gerente).
  - Identificadores e utilitários (UUIDv7 monotônico, CPF/CNPJ incl. alfanumérico, GTIN, slugify, formatação BRL, valor por extenso pt-BR, parser de `DATABASE_URL`/durações).
  - Domínios críticos (parcelamento/rateio financeiro e de compras, placeholders de contrato, transições e respostas de OS, cursor e camelCase do sync, buckets do dashboard, neutralização de fórmula CSV, renderização PDF 1.4, verificação HMAC-SHA256 do webhook Mercado Pago e integridade do catálogo de permissões/códigos LC 116).

### Ponto de extensão futuro (Emissão Fiscal)

Quando o novo sistema de emissão de NF-e / NFS-e for definido, os pontos de integração estão isolados em:
1. `backend/src/routes/fiscal/mod.rs`: substituir os stubs `acbr_disabled_company` e `acbr_disabled_platform` pelas chamadas ao novo provedor (certificado, emissão de NF-e/NFS-e, consulta de status, cancelamento, carta de correção e inutilização) e retornar `available: true` em `GET /v1/fiscal/settings`.
2. `backend/src/routes/billing/service.rs`: disparar emissão automática da NFS-e da assinatura após `mark_paid`, se habilitado em `platform_fiscal_settings`.
3. `backend/src/main.rs`: adicionar eventual worker periódico de polling de notas pendentes/alertas de vencimento de certificado, se exigido pelo novo provedor.

---

## 11. Benchmark Comparativo: Go (`./api`) vs Rust (`./backend`)

Medição em Docker Linux (PostgreSQL 18 isolado, cada API rodada separadamente com `--cpus=1 --memory=1g --memory-swap=1g`, 64 conexões HTTP/1.1 keep-alive, 3 s warmup + 15 s medidos, 0 erros em todos os cenários).

### Build, Artefatos e Base de Código

| Métrica | Go (`./api`) | Rust (Inicial) | Rust (Otimizado) |
| :--- | ---: | ---: | ---: |
| **Código-fonte** | 214 arquivos / 63.575 linhas (2.167 KB) | 69 arquivos / 60.673 linhas (1.911 KB) | 69 arquivos / ~60.9k linhas |
| **Build Docker (`--no-cache`)** | 85,86 s | 479,54 s | 435,03 s |
| **Binário ELF Linux** | 28,9 MiB (`-s -w`) | 46,3 MiB (sem strip) | 35,3 MiB (`strip=true`, `lto="thin"`) |
| **Imagem Docker final** | 185,4 MiB | 188,8 MiB | 176,7 MiB |
| **Partida normal (`/health/ready`, méd. 3×)** | 618,8 ms | 584,2 ms | 644,2 ms |
| **RAM Idle / Pico cgroup** | 41,5 MiB / 83,45 MiB | 44,0 MiB / 98,55 MiB | 43,2 MiB / 91,16 MiB |

### Throughput (RPS) e Latência (`p50 / p95 / p99`)

| Cenário | Go RPS (`p50/p95/p99`) | Rust Inicial RPS | Rust Otimizado RPS (`p50/p95/p99`) |
| :--- | :--- | ---: | :--- |
| **`/health/live`** | **9.033,9** (5,0 / 26,6 / 42,4 ms) | 6.173,4 | 6.260,1 (10,0 / **15,9 / 20,5 ms**) |
| **`/openapi/v1.json`** | **997,6** (61,6 / 95,6 / 117,6 ms) | 106,5 | 532,2 (114,8 / 166,8 / 211,3 ms) |
| **`/v1/enums`** *(JWT + cache)* | 1.632,5 (23,4 / 90,8 / 104,6 ms) | 1.287,4 | **2.212,9** (28,1 / **40,6 / 53,5 ms**) |
| **`/v1/products?page=0&size=20`** *(JWT + DB)* | 864,7 (83,0 / 108,3 / 158,0 ms) | 654,7 | **899,5** (**68,0 / 92,8 / 121,5 ms**) |
| **`/v1/dashboard/summary`** *(JWT + DB)* | **1.649,2** (25,0 / 82,1 / 89,9 ms) | 359,4 | 1.288,7 (46,7 / **68,4** / 91,2 ms) |

Otimizações aplicadas no Rust para alcançar os resultados acima: `strip = true` + `lto = "thin"`, `MALLOC_ARENA_MAX=2`, detecção de cgroups v2/v1 para `worker_threads` do Tokio, pré-serialização em `Bytes` de `/openapi/v1.json` e `/v1/enums`, gzip `Fastest` apenas `>= 1024 B`, `TraceLayer` em nível `DEBUG` e consolidação em 1 único round-trip SQL no `/v1/dashboard/summary` e `/v1/products`.


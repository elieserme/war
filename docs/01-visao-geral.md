# 01 — Visão geral, arquitetura e convenções

## 1. Objetivo

Construir um ERP SaaS simples, rápido e acessível para micro e pequenas empresas brasileiras (MEI, Simples Nacional), cobrindo o ciclo **comprar → estocar → vender/prestar serviço → receber/pagar**, com uso em navegador (gestão e operação) e em celular (operação em campo e balcão).

### 1.1 Perfis de usuário

| Perfil | Onde usa | O que faz |
|--------|----------|-----------|
| Dono (`owner`) | Admin, Web, Mobile | Tudo; cria a conta no signup; não pode ser removido |
| Administrador (`admin`) | Admin, Web, Mobile | Configura empresa, usuários, roles, cadastros base |
| Gerente (`manager`) | Web, Mobile | Aprova descontos, compras, relatórios, financeiro |
| Vendedor (`seller`) | Web, Mobile | Orçamentos, vendas, PDV, consulta estoque, clientes |
| Técnico (`technician`) | Web, Mobile | Ordens de serviço atribuídas a ele |
| Estoquista (`stock_keeper`) | Web, Mobile | Movimentações, transferências, inventário, recebimento de compras |
| Financeiro (`finance`) | Web | Contas a pagar/receber, baixas, contas bancárias, caixa |

### 1.2 Módulos e escopo da v1

| Módulo | Inclui na v1 | Fora da v1 |
|--------|--------------|------------|
| Identidade | Signup (usuário + empresa), signin, refresh, signout, recuperação e troca de senha, convites, roles e permissões, troca de tenant | SSO, 2FA (preparar campos), super admin |
| Empresa | Dados cadastrais, logo, lojas/filiais (com imagem), configurações | Planos e cobrança do SaaS |
| Cadastros | Parceiros (clientes/fornecedores) com endereços e contatos, unidades, marcas, categorias (com imagem), produtos e serviços (com imagem e galeria) | Grade/variações de produto, tabelas de preço múltiplas |
| Estoque | Depósitos, saldos, movimentações, ajuste, transferência, inventário, custo médio, estoque mínimo | Lotes/validade, número de série por item |
| Compras | Pedido de compra, recebimento (entrada no estoque + conta a pagar) | Cotação com vários fornecedores, importação de XML de NF-e (preparar) |
| Vendas | Orçamento, pedido, PDV/venda rápida, pagamentos múltiplos, sessão de caixa, comissões simples | NF-e/NFC-e, TEF integrado |
| Ordens de serviço | Abertura, equipamentos, itens (peças e serviços), fluxo de status, fotos, assinatura, fechamento e faturamento | Agenda de técnicos, contratos recorrentes |
| Financeiro | Contas bancárias/caixa, plano de contas, centros de custo, contas a pagar/receber com parcelas, baixas, transferências, fluxo de caixa, DRE simplificado | Conciliação bancária OFX, boleto/PIX registrados |
| Auditoria | Lixeira, restauração, histórico de alterações por registro | Exportação de logs |
| Relatórios | Dashboard, vendas por período/produto/vendedor, estoque valorizado, estoque baixo, contas vencidas | BI customizável |

## 2. Arquitetura

```
                ┌──────────────────────┐   ┌──────────────────────┐   ┌──────────────────────┐
                │ Admin (refine + MUI) │   │ Web (Metronic demo6) │   │ Mobile (Expo / RN)   │
                │ admin.dominio.com.br │   │ app.dominio.com.br   │   │ iOS / Android        │
                └──────────┬───────────┘   └──────────┬───────────┘   └──────────┬───────────┘
                           │ HTTPS + JWT (CORS)       │ HTTPS + JWT (CORS)       │ HTTPS + JWT
                           └───────────────┬──────────┴───────────────┬──────────┘
                                           ▼                          ▼
                              ┌─────────────────────────────────────────────┐
                              │ API Rust (axum)  api.dominio.com.br/v1      │
                              │ CORS, compressão, JWT (rate limit na CDN)   │
                              │ sqlx + CRUD genérico (Spec) + histórico     │
                              └──────┬───────────────────┬──────────────┬───┘
                                     │ sqlx (TLS)        │ S3 API       │ SMTP
                                     ▼                   ▼              ▼
                           ┌──────────────────┐ ┌────────────────┐ ┌───────────┐
                           │ PostgreSQL 18    │ │ RustFS / R2 /  │ │ Provedor  │
                           │ migrations sqlx  │ │ MinIO / S3     │ │ de e-mail │
                           │ tenant_id, audit │ │ imagens e docs │ └───────────┘
                           └──────────────────┘ └────────────────┘
```

Princípios:

1. **API única** para os três clientes; nenhum cliente acessa banco ou storage diretamente (exceto download via URL pública/assinada gerada pela API).
2. **Contrato OpenAPI gerado pela API** (`/openapi/v1.json`) descreve as rotas; os clientes declaram os próprios tipos (arquivo 02 §15.3).
3. **Stateless:** a API não guarda sessão em memória; pode escalar horizontalmente.
4. **Isolamento de tenant:** um banco compartilhado, com `tenant_id` em toda tabela de empresa; o tenant é o id da empresa (o CNPJ), vindo do token, e a API filtra toda consulta por ele (arquivo 02 §6).
5. **Código assíncrono (`async`/`await` sobre o tokio):** o acesso ao banco, ao storage e aos serviços externos não bloqueia threads ([02-api.md §3.2](02-api.md#32-modelo-de-execução-asyncawait)).

## 3. Estrutura do repositório

O repositório **não é um monorepo com workspaces**: cada pasta na raiz é um projeto independente, com suas próprias dependências, scripts e job de CI.

```
erp/
├── backend/                 # API em Rust (axum, sqlx); estrutura em 02 §2
│   ├── src/                 # o crate decisao (lib + binário)
│   ├── migrations/          # migrations SQL do sqlx (03)
│   ├── tests/               # testes de integração (cargo test, 09)
│   ├── Dockerfile           # build no rust:slim, execução no debian:trixie-slim
│   ├── docker-compose.yml   # local: PostgreSQL 18 e a API (§6)
│   └── docker-compose.prod.yml  # produção: PostgreSQL 18 e a API, S3 externo (§6)
├── admin/                   # refine.dev + React + MUI (Vite), npm
├── frontend/                # web, criado a partir de templates/frontend/ (Metronic React, layout demo 6), npm
├── app/                     # mobile Expo, criado a partir de templates/mobile/ (React Navigation), npm
├── templates/               # fontes originais das templates (somente leitura)
│   ├── frontend/            # Metronic 9.5 React/Vite (base do frontend/)
│   └── mobile/              # Soft UI Pro React Native (base do app/)
├── docs/                    # esta especificação + DECISIONS.md
└── .github/workflows/       # um workflow por projeto, filtrado pela pasta (backend/**, admin/**, ...)
```

- Gerenciador JS: **npm** em cada projeto (`package-lock.json` próprio). Por enquanto não há `packages/`, pnpm workspaces nem Turborepo; se o código compartilhado crescer, a unificação pode ser reavaliada e registrada em `DECISIONS.md`.
- Cada cliente (`admin/`, `frontend/`, `app/`) tem dentro de si:
  - `src/api/`: tipos gerados do OpenAPI (`schema.d.ts`), cliente HTTP com `openapi-fetch` e refresh de token;
  - `src/shared/`: validadores (CPF, CNPJ alfanumérico, CEP, GTIN), formatadores (BRL, datas), schemas zod e labels pt-BR.
- O código de `src/shared/` é duplicado entre os clientes e deve manter os **mesmos casos de teste** (§5.3). Ao alterar um validador, alterar nos três.
- **Previsto:** script `npm run gen:api` em cada cliente, que lê o contrato commitado `backend/openapi/openapi.json` (a exportar no build da API, ver [02-api.md §15](02-api.md#15-openapi-e-scalar-ui)) e gera `src/api/schema.d.ts` com `openapi-typescript`. O CI de cada cliente roda quando `backend/openapi/openapi.json` muda e falha se o arquivo gerado estiver desatualizado.

## 4. Stack e versões

Usar a **versão estável mais recente** de cada item na data de geração, respeitando o mínimo abaixo.

| Camada | Tecnologia | Versão mínima |
|--------|-----------|---------------|
| Linguagem API | Rust (edition 2024; toolchain fixada em `backend/mise.toml`) | 1.94 (`rust-version`) |
| Framework | axum (`tower-http` para CORS, compressão e captura de panics), binário nativo na imagem `debian:trixie-slim` | 0.8 |
| Modelo de execução | `async`/`await` sobre o tokio (multi-thread) | 1 |
| Persistência | sqlx com PostgreSQL (SQL escrito à mão, pool `PgPool`); CRUD genérico pelos `Spec` (`core/model.rs` + `core/resource.rs`, arquivo 02 §8.1) | 0.9 |
| Auditoria e lixeira | Histórico da API (`audit_revision` + `audit_record`, gravado pela transação da requisição, `core/audit.rs`) | — |
| Migrações | Arquivos SQL em `backend/migrations/` (`sqlx::migrate!`, embutidos no binário), aplicados no start | 0.9 |
| Autenticação | JWT RS256 (`jsonwebtoken`); senhas Argon2id (`argon2`), bcrypt antigo aceito (`bcrypt`) | estável mais recente |
| OpenAPI | Documento montado pela API (`core/openapi.rs`) + Scalar UI (dev e produção) | — |
| Banco | PostgreSQL | 18 (tem `uuidv7()` nativo) |
| Storage | `rusty-s3` (URLs pré-assinadas) com `reqwest` | 0.10 |
| Imagens | `image` (JPEG, PNG, WebP) | 0.25 |
| E-mail | `lettre` (SMTP com rustls) | 0.11 |
| Rate limit | Regras de rate limiting da CDN, fora da API (02 §8.3) | — |
| Relatórios PDF | Gerador próprio (`reports/pdf.rs`, Helvetica padrão, sem dependência) | — |
| Build | Cargo (`cargo build`, `cargo test`, `cargo clippy`, `cargo fmt`) | — |
| Frontend admin | React, refine (`@refinedev/core`, `@refinedev/mui`, `@refinedev/react-router-v6`), MUI, i18next, react-imask | Hoje React 18, refine 4, MUI 6 (05 §3); previsto React 19, refine 5, MUI 7 |
| Frontend web | Template Metronic 9.5 (`templates/frontend/`): React 19, Vite, TypeScript, Tailwind 4, ReUI/Radix, React Router 7, layout demo 6 | versões da template |
| Mobile | Template Soft UI Pro React Native (`templates/mobile/`): Expo, React Native, React Navigation 7 (drawer + stack) | SDK 53 do template; atualizar para o estável mais recente se não quebrar o template |
| Estado servidor (web/mobile) | TanStack Query | 5 |
| Formulários | react-hook-form + zod | 7 / 3+ |
| Node | Node.js LTS | 22 |

## 5. Convenções globais

### 5.1 Idioma e nomes

- Código, tabelas, colunas, rotas e campos JSON em **inglês**. Textos de interface, mensagens de erro exibidas e e-mails em **pt-BR**.
- Tabelas no plural `snake_case` (`sales_orders`); colunas `snake_case`; JSON **camelCase** (`serde` com `rename_all = "camelCase"` nas structs, ou o nome JSON de cada campo do `Spec`).
- Rotas REST no plural `kebab-case`: `/v1/sales-orders`, `/v1/product-categories`.
- Ações que não são CRUD: `POST /recurso/{id}/acao` (ex.: `POST /sales-orders/{id}/complete`).

### 5.2 Tipos

| Conceito | Banco | Rust | JSON |
|----------|-------|------|------|
| ID | `UUID` (v7) | `uuid::Uuid` (`ids::new_id()`, monotônico no processo) | string |
| Tenant | coluna `tenant_id VARCHAR(14)`; `company.id` é `VARCHAR(14)` (CNPJ ou CPF) | `String` (claim `tid` do token) | não vai no corpo (vem do token) |
| Dinheiro | `NUMERIC(15,2)` | `rust_decimal::Decimal` (escala 2) | string `"1234.50"` (`json::decimal`) |
| Quantidade | `NUMERIC(15,4)` | `Decimal` (escala 4) | string `"2.5000"` |
| Percentual | `NUMERIC(7,4)` | `Decimal` (escala 4) | string `"12.5000"` (= 12,5%) |
| Data e hora | `TIMESTAMPTZ` (UTC) | `chrono::DateTime<Utc>` (microssegundos) | ISO 8601 `"2026-10-20T13:00:00Z"` (`json::instant`) |
| Data | `DATE` | `chrono::NaiveDate` | `"2026-10-20"` |
| Enum | `TEXT` + `CHECK` | `String` com os valores de `util/enums.rs` (`snake_case`) | string `"in_progress"` |
| Caminho de arquivo | `TEXT` (chave do objeto no bucket) | `String` | `imagePath` + campo derivado `imageUrl` |

- Fuso de exibição: `America/Sao_Paulo`. A API grava sempre em UTC; filtros por data (`dateFrom`, `dateTo`) são interpretados no fuso da empresa (`companies.timezone`).
- Formatação na interface: moeda `R$ 1.234,50`, data `20/10/2026`, documentos com máscara (`000.000.000-00`, `00.000.000/0000-00`, `00000-000`).

### 5.3 Documentos brasileiros

- **CPF:** 11 dígitos, validação dos dígitos verificadores.
- **CNPJ:** 14 caracteres. A partir de julho de 2026 a Receita Federal emite **CNPJ alfanumérico** (12 primeiros caracteres `[0-9A-Z]`, 2 dígitos verificadores numéricos, cálculo módulo 11 usando o valor ASCII − 48 de cada caractere). O validador deve aceitar os dois formatos. Armazenar normalizado: sem pontuação, maiúsculo.
- **CEP:** 8 dígitos. Consulta de endereço via `GET /v1/utils/cep/{cep}` (a API faz proxy para BrasilAPI/ViaCEP com cache).
- **Consulta de CNPJ** no signup e no cadastro de parceiros: `GET /v1/utils/cnpj/{cnpj}` (proxy BrasilAPI) para pré-preencher razão social, nome fantasia e endereço.
- **UF:** `CHAR(2)`; **código IBGE do município:** `CHAR(7)`.
- Os validadores existem em Rust (`backend/src/core/documents.rs`: CNPJ, CPF, GTIN, CEP e UF) e em TypeScript (`src/shared/` de cada cliente) com os **mesmos casos de teste**.

### 5.4 Qualidade

- Rust: testes de integração (`cargo test`) que sobem a API numa porta livre sobre um PostgreSQL real, `cargo fmt --check` e `cargo clippy --all-targets -- -D warnings`, conferidos no CI.
- TS: ESLint + Prettier, `tsc --noEmit`, testes com Vitest (web/admin) e Jest (mobile).
- Commits no padrão Conventional Commits.
- CI (GitHub Actions, `.github/workflows/`, um workflow por projeto, em push na `main` filtrado pela pasta, e manual):
  - `backend.yml` (push na `main` e PRs que alteram `backend/**`): `cargo fmt --check`, `cargo clippy --all-targets --locked -- -D warnings`, `cargo test --locked` (com os binários do PostgreSQL embarcado baixados do Maven Central e em cache) e o build da imagem do `backend/Dockerfile` (`linux/arm64`). Em push na `main`, a imagem vai para o Docker Hub como `<DOCKER_USER>/backend:latest` e `:<sha>` (secrets `DOCKER_USER` e `DOCKER_TOKEN`), a tag que o servidor usa no `docker-compose.prod.yml` (`API_IMAGE`); um PR só faz o build.
  - `admin.yml` e `frontend.yml`: `npm install` e `npm run build` com `VITE_API_URL` dos secrets, e deploy no Cloudflare Pages. Não rodam lint, typecheck nem testes.
  - `website.yml`: build do Hugo e deploy no Cloudflare Pages.
  - **Previstos:** lint, typecheck e testes nos clientes, e a verificação do contrato OpenAPI.

## 6. Infraestrutura local

**Em dev**, a API precisa de um PostgreSQL 16+ e de um par de chaves RSA para o JWT. `backend/docker-compose.yml` sobe os dois serviços (PostgreSQL 18 com o papel `decisao` de `docker/init.sql`, e a API com storage em memória e e-mail no log):

```shell
cd backend
mkdir -p dev/jwt
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out dev/jwt/jwt-private.pem
openssl rsa -in dev/jwt/jwt-private.pem -pubout -out dev/jwt/jwt-public.pem
docker compose up --build                 # API em http://localhost:8080
```

Sem Docker para a API, com o banco do compose ou outro: `cargo run` com `DATABASE_URL`, `JWT_*_KEY_LOCATION`, `STORAGE_BACKEND=memory` e `MAIL_MOCK=true` (backend/README.md). As migrations rodam no start.

**Em produção**, `backend/docker-compose.prod.yml` (projeto `decisao-rust`) sobe só dois serviços: o PostgreSQL 18 e a API. Não há HAProxy, segunda instância, pgAdmin nem autoheal. TLS e domínio ficam no proxy ou na CDN na frente do servidor, que encaminha para a porta `API_PORT` (padrão `8081`).

```shell
cd backend
cp .env.prod.example .env                 # senhas do banco, URLs, S3 e SMTP
mkdir -p jwt
openssl genrsa -out jwt/private.pem 2048 && openssl rsa -in jwt/private.pem -pubout -out jwt/public.pem
sudo chown -R 1654 jwt                    # o usuário app da imagem lê as chaves
docker compose -f docker-compose.prod.yml pull api     # a imagem do CI (API_IMAGE); ou up -d --build
docker compose -f docker-compose.prod.yml up -d
docker compose -f docker-compose.prod.yml run --rm api seed-demo   # opcional: empresa de demonstração (08 §4)
```

| Serviço | Imagem | Detalhes |
|---------|--------|----------|
| `database` | `postgres:18` | Volume `pgdata`; porta só em `127.0.0.1` (`DB_PORT`, padrão `5433`; backup, `psql`); `docker/init-prod.sh` cria, no primeiro start, o papel `DB_USERNAME` (sem superusuário) dono do database `DB_NAME` |
| `api` | `API_IMAGE` (`<DOCKER_USER>/backend:latest`, publicada pelo `backend.yml`; ou construída do `Dockerfile` com `--build`) | `mem_limit: 512m`, `restart: unless-stopped`, `stop_grace_period: 30s` (o SIGTERM termina as requisições em andamento), `STORAGE_BACKEND=s3`, `CORS_ENABLED=true`, chaves do JWT montadas de `JWT_DIR` em `/run/secrets/jwt`, logs `json-file` com rotação |

- O `.env` (fora do git e da imagem) traz `POSTGRES_PASSWORD`, `DB_PASSWORD`, `WEB_URL`, `ADMIN_URL`, `S3_*` e `SMTP_*`; o compose recusa subir sem os obrigatórios. O modelo é `backend/.env.prod.example`.
- O storage em produção é um S3 externo (AWS, R2, B2, MinIO...; variáveis `S3_*`, 02 §4, com `S3_ENDPOINT` sempre informado); o compose não sobe RustFS nem Mailpit.
- As migrations do sqlx rodam no start da API (`MIGRATE_AT_START=true`), uma vez para o banco todo, e em seguida o catálogo de permissões é sincronizado com o código; o signup não cria nada no schema, só as linhas da empresa nova.
- O banco usa **um usuário**, o dono do database, que roda as migrations e as requisições (arquivo 03 §13).
- 512 MB por instância é o teto (`mem_limit`); um binário nativo sem GC fica bem abaixo disso.

### Portas padrão de desenvolvimento

| Serviço | URL |
|---------|-----|
| API | http://localhost:8080/v1 |
| Documentação da API (Scalar UI, dev e produção) | http://localhost:8080/docs |
| Contrato OpenAPI | http://localhost:8080/openapi/v1.json |
| Health | http://localhost:8080/q/health (`/live`, `/ready`) |
| Admin | http://localhost:5173 |
| Web | http://localhost:5174 |
| Mobile (Expo) | Expo Go / dev client, `EXPO_PUBLIC_API_URL=http://<ip-da-máquina>:8080/v1` |

Não há Mailpit nem RustFS locais: em dev o e-mail usa o mailer mock (`MAIL_MOCK=true`, o conteúdo aparece no log da API) e o storage fica em memória (`STORAGE_BACKEND=memory`). Para testar com S3, aponte as variáveis `S3_*` para um RustFS ou MinIO.

## 7. Segurança e LGPD

- HTTPS obrigatório em produção; HSTS no proxy.
- Senhas com **Argon2id**; tokens de convite, recuperação e refresh guardados **apenas como hash SHA-256**.
- Dados pessoais (CPF, telefone, e-mail, endereço) só aparecem para usuários com permissão de leitura do recurso.
- Logs da API **não** registram corpo de requisição de rotas de auth nem documentos/senhas.
- Registro do aceite dos termos de uso e política de privacidade no signup (`custom_user.terms_accepted_at`, `company.terms_version`; por enquanto a versão gravada é sempre `1`).
- Endpoint de exportação dos dados do tenant (JSON) planejado para v1.1; exclusão definitiva de tenant via processo manual na v1.
- Uploads: validação de tipo pelo conteúdo (magic bytes), limite de tamanho, nomes de arquivo gerados pela API (nunca usar o nome enviado como chave).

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
                              │ API Quarkus    api.dominio.com.br/v1        │
                              │ CORS, compressão, JWT (rate limit na CDN)   │
                              │ Panache + CustomBaseResource + Envers       │
                              └──────┬───────────────────┬──────────────┬───┘
                                     │ Hibernate (TLS)   │ S3 API       │ SMTP
                                     ▼                   ▼              ▼
                           ┌──────────────────┐ ┌────────────────┐ ┌───────────┐
                           │ PostgreSQL 18    │ │ RustFS / R2 /  │ │ Provedor  │
                           │ Flyway           │ │ MinIO / S3     │ │ de e-mail │
                           │ tabelas _rev     │ │ imagens e docs │ └───────────┘
                           └──────────────────┘ └────────────────┘
```

Princípios:

1. **API única** para os três clientes; nenhum cliente acessa banco ou storage diretamente (exceto download via URL pública/assinada gerada pela API).
2. **Contrato OpenAPI gerado pela API** (`/q/openapi`) descreve as rotas; os clientes declaram os próprios tipos (arquivo 02 §15.3).
3. **Stateless:** a API não guarda sessão em memória; pode escalar horizontalmente.
4. **Isolamento de tenant:** um schema PostgreSQL por empresa (`multitenant=SCHEMA`); o tenant é o id da empresa (o CNPJ), vindo do token, e a sessão do Hibernate abre no schema dela (arquivo 02 §6).
5. **Código imperativo em virtual threads:** cada requisição roda em uma virtual thread, com código sequencial e bibliotecas bloqueantes; nada de programação reativa ([02-api.md §3.2](02-api.md#32-modelo-de-execução-virtual-threads-sem-programação-reativa)).

## 3. Estrutura do repositório

O repositório **não é um monorepo com workspaces**: cada pasta na raiz é um projeto independente, com suas próprias dependências, scripts e job de CI.

```
erp/
├── api/                     # API em Quarkus (Java 25, Maven, build nativo); estrutura em 02 §2
│   ├── docker-compose.yml   # produção: HAProxy, api01 e api02, PostgreSQL 18, pgAdmin e autoheal (§6)
│   └── src/main/docker/     # Dockerfiles (o CI usa o Dockerfile.native) e haproxy.cfg
├── admin/                   # refine.dev + React + MUI (Vite), npm
├── frontend/                # web, criado a partir de templates/frontend/ (Metronic React, layout demo 6), npm
├── app/                     # mobile Expo, criado a partir de templates/mobile/ (React Navigation), npm
├── templates/               # fontes originais das templates (somente leitura)
│   ├── frontend/            # Metronic 9.5 React/Vite (base do frontend/)
│   └── mobile/              # Soft UI Pro React Native (base do app/)
├── docs/                    # esta especificação + DECISIONS.md
└── .github/workflows/       # um workflow por projeto, filtrado pela pasta (api/**, admin/**, ...)
```

- Gerenciador JS: **npm** em cada projeto (`package-lock.json` próprio). Por enquanto não há `packages/`, pnpm workspaces nem Turborepo; se o código compartilhado crescer, a unificação pode ser reavaliada e registrada em `DECISIONS.md`.
- Cada cliente (`admin/`, `frontend/`, `app/`) tem dentro de si:
  - `src/api/`: tipos gerados do OpenAPI (`schema.d.ts`), cliente HTTP com `openapi-fetch` e refresh de token;
  - `src/shared/`: validadores (CPF, CNPJ alfanumérico, CEP, GTIN), formatadores (BRL, datas), schemas zod e labels pt-BR.
- O código de `src/shared/` é duplicado entre os clientes e deve manter os **mesmos casos de teste** (§5.3). Ao alterar um validador, alterar nos três.
- Script `npm run gen:api` em cada cliente: lê o contrato commitado `api/openapi/openapi.json` (exportado pelo build da API, ver [02-api.md §15](02-api.md#15-openapi-scalar-ui-e-swagger-ui)) e gera `src/api/schema.d.ts` com `openapi-typescript`. O CI de cada cliente roda quando `api/openapi/openapi.json` muda e falha se o arquivo gerado estiver desatualizado.

## 4. Stack e versões

Usar a **versão estável mais recente** de cada item na data de geração, respeitando o mínimo abaixo.

| Camada | Tecnologia | Versão mínima |
|--------|-----------|---------------|
| Linguagem API | Java | 25 |
| Framework | Quarkus (build nativo com GraalVM/Mandrel para Java 25) | estável mais recente com suporte a Java 25 |
| Modelo de execução | Imperativo em **virtual threads** (`@RunOnVirtualThread`); sem Quarkus reativo (Mutiny, Hibernate Reactive, clientes reativos) | Java 25 |
| Persistência | Hibernate ORM com Panache (active record); CRUD pelo `CustomBaseResource` (arquivo 02 §8.1) | versões do Quarkus |
| Auditoria e lixeira | Hibernate Envers | versão do Quarkus |
| Migrações | Flyway (`quarkus-flyway`), rodado pelo `CustomTenantSchemas` em `public` e em cada schema de empresa | versão do Quarkus |
| Autenticação | SmallRye JWT (RS256) | versão do Quarkus |
| OpenAPI | SmallRye OpenAPI + Scalar UI (dev e produção) + Swagger UI (só dev) | versão do Quarkus |
| Banco | PostgreSQL | 18 (tem `uuidv7()` nativo) |
| Storage | `quarkus-amazon-s3` (Quarkiverse) | estável mais recente |
| Rate limit | Regras de rate limiting da CDN, fora da API (02 §8.3) | — |
| Relatórios PDF | JasperReports (`quarkus-jasperreports`, Quarkiverse) | estável mais recente com suporte a nativo |
| Build | Maven (wrapper `./mvnw`) | 3.9 |
| Frontend admin | React, refine (`@refinedev/core`, `@refinedev/mui`, `@refinedev/react-router-v6`), MUI, i18next, react-imask | Hoje React 18, refine 4, MUI 6 (05 §3); previsto React 19, refine 5, MUI 7 |
| Frontend web | Template Metronic 9.5 (`templates/frontend/`): React 19, Vite, TypeScript, Tailwind 4, ReUI/Radix, React Router 7, layout demo 6 | versões da template |
| Mobile | Template Soft UI Pro React Native (`templates/mobile/`): Expo, React Native, React Navigation 7 (drawer + stack) | SDK 53 do template; atualizar para o estável mais recente se não quebrar o template |
| Estado servidor (web/mobile) | TanStack Query | 5 |
| Formulários | react-hook-form + zod | 7 / 3+ |
| Node | Node.js LTS | 22 |

## 5. Convenções globais

### 5.1 Idioma e nomes

- Código, tabelas, colunas, rotas e campos JSON em **inglês**. Textos de interface, mensagens de erro exibidas e e-mails em **pt-BR**.
- Tabelas no plural `snake_case` (`sales_orders`); colunas `snake_case`; JSON **camelCase** (padrão do Jackson com os nomes dos campos Java).
- Rotas REST no plural `kebab-case`: `/v1/sales-orders`, `/v1/product-categories`.
- Ações que não são CRUD: `POST /recurso/{id}/acao` (ex.: `POST /sales-orders/{id}/complete`).

### 5.2 Tipos

| Conceito | Banco | Java | JSON |
|----------|-------|------|------|
| ID | `UUID` (v7) | `java.util.UUID` (gerado no `@PrePersist`) | string |
| Tenant | schema `tenant_<id>`; `company.id` é `VARCHAR(14)` (CNPJ ou CPF) | `String` (claim `tid`) | não vai no corpo (vem do token) |
| Dinheiro | `NUMERIC(15,2)` | `BigDecimal` (escala 2) | string `"1234.50"` |
| Quantidade | `NUMERIC(15,4)` | `BigDecimal` (escala 4) | string `"2.5000"` |
| Percentual | `NUMERIC(7,4)` | `BigDecimal` (escala 4) | string `"12.5000"` (= 12,5%) |
| Data e hora | `TIMESTAMPTZ` (UTC) | `Instant` | ISO 8601 `"2026-10-20T13:00:00Z"` |
| Data | `DATE` | `LocalDate` | `"2026-10-20"` |
| Enum | `TEXT` + `CHECK` | `enum` com `AttributeConverter` e `@JsonValue` (`snake_case`) | string `"in_progress"` |
| Caminho de arquivo | `TEXT` (chave do objeto no bucket) | `String` | `imagePath` + campo derivado `imageUrl` |

- Fuso de exibição: `America/Sao_Paulo`. A API grava sempre em UTC; filtros por data (`dateFrom`, `dateTo`) são interpretados no fuso da empresa (`companies.timezone`).
- Formatação na interface: moeda `R$ 1.234,50`, data `20/10/2026`, documentos com máscara (`000.000.000-00`, `00.000.000/0000-00`, `00000-000`).

### 5.3 Documentos brasileiros

- **CPF:** 11 dígitos, validação dos dígitos verificadores.
- **CNPJ:** 14 caracteres. A partir de julho de 2026 a Receita Federal emite **CNPJ alfanumérico** (12 primeiros caracteres `[0-9A-Z]`, 2 dígitos verificadores numéricos, cálculo módulo 11 usando o valor ASCII − 48 de cada caractere). O validador deve aceitar os dois formatos. Armazenar normalizado: sem pontuação, maiúsculo.
- **CEP:** 8 dígitos. Consulta de endereço via `GET /v1/utils/cep/{cep}` (a API faz proxy para BrasilAPI/ViaCEP com cache).
- **Consulta de CNPJ** no signup e no cadastro de parceiros: `GET /v1/utils/cnpj/{cnpj}` (proxy BrasilAPI) para pré-preencher razão social, nome fantasia e endereço.
- **UF:** `CHAR(2)`; **código IBGE do município:** `CHAR(7)`.
- Os validadores existem em Java (hoje só o CNPJ, em `api/src/main/java/net/decisao/auth/Cnpj.java`) e em TypeScript (`src/shared/` de cada cliente) com os **mesmos casos de teste**.

### 5.4 Qualidade

- Java: testes JUnit 5 + RestAssured e ArchUnit, cobertura com JaCoCo (relatório, sem mínimo) e build nativo no CI. **Previstos:** formatação com Spotless (palantir-java-format) e compilação com `-Werror`; hoje nenhum dos dois está no `pom.xml`.
- TS: ESLint + Prettier, `tsc --noEmit`, testes com Vitest (web/admin) e Jest (mobile).
- Commits no padrão Conventional Commits.
- CI (GitHub Actions, `.github/workflows/`, um workflow por projeto, em push na `main` filtrado pela pasta, e manual):
  - `api.yml`: `./mvnw verify -Dnative` (os `@QuarkusTest` e o ArchUnit na JVM, o binário nativo e os `*IT` contra ele) e, se tudo passar, build e push da imagem `Dockerfile.native` no Docker Hub. Não há lint, formatação nem conferência do contrato OpenAPI (02 §15.3).
  - `admin.yml` e `frontend.yml`: `npm install` e `npm run build` com `VITE_API_URL` dos secrets, e deploy no Cloudflare Pages. Não rodam lint, typecheck nem testes.
  - `website.yml`: build do Hugo e deploy no Cloudflare Pages.
  - **Previstos:** lint, typecheck e testes nos clientes, e a verificação do contrato OpenAPI.

## 6. Infraestrutura local

**Em dev** não há docker-compose: `./mvnw quarkus:dev` sobe sozinho, pelos Dev Services, o PostgreSQL 18 e o S3 de teste (Floci); os e-mails usam o mailer mock e aparecem no log.

**Em produção**, `api/docker-compose.yml` (versão simplificada; o arquivo real também tem healthchecks, a rede `live` e as variáveis comuns em `x-common-variables`):

```yaml
services:
  autoheal:                      # reinicia os containers marcados com autoheal=true que ficam unhealthy
    image: willfarrell/autoheal:latest

  lb:                            # HAProxy na frente das duas instâncias (src/main/docker/haproxy.cfg)
    image: haproxy:3.4.2-trixie
    ports: ["80:8080", "443:8443"]

  api01:                         # e api02, igual, nas portas 8402/8452
    build: { context: ., dockerfile: ./src/main/docker/Dockerfile.native }
    environment: { QUARKUS_HTTP_PORT: 8401, QUARKUS_HTTP_SSL_PORT: 8451 }
    depends_on: { database: { condition: service_healthy } }
    healthcheck: { test: ["CMD", "curl", "--fail", "http://localhost:8401/q/health"] }
    secrets: [jwt-private.pem, jwt-public.pem]   # montados em /run/secrets (02 §4)

  database:
    image: postgres:18.6-trixie
    environment:
      POSTGRES_DB: ${CUSTOM_DB_NAME:-api}
      POSTGRES_USER: ${QUARKUS_DATASOURCE_USERNAME}
      POSTGRES_PASSWORD: ${QUARKUS_DATASOURCE_PASSWORD}
    volumes: [data:/var/lib/postgresql]

  dba:                           # pgAdmin
    image: dpage/pgadmin4:9.17.0
    ports: ["8090:8090"]

volumes: { data: {} }

secrets:                         # par de chaves do JWT, gerado no servidor e nunca commitado (api/secrets/)
  jwt-private.pem: { file: ./secrets/jwt-private.pem }
  jwt-public.pem: { file: ./secrets/jwt-public.pem }
```

- O storage em produção é um S3 externo (variáveis `S3_*`, 02 §4); o compose não sobe RustFS nem Mailpit.
- As migrations Flyway rodam no start da API: `CustomTenantSchemas` migra `public` (`db/migration`) e depois o schema de cada empresa (`db/tenant`); o signup cria e migra o schema da empresa nova.
- O banco usa **um usuário**, o dono do database, que roda as migrations e as requisições e pode criar schemas (arquivo 03 §13).

### Portas padrão de desenvolvimento

| Serviço | URL |
|---------|-----|
| API | http://localhost:8080/v1 |
| Documentação da API (Scalar UI, dev e produção) | http://localhost:8080/docs/ |
| Documentação da API (Swagger UI, só em dev) | http://localhost:8080/q/swagger-ui |
| Contrato OpenAPI 3.1 | http://localhost:8080/q/openapi (`?format=json`) |
| Admin | http://localhost:5173 |
| Web | http://localhost:5174 |
| Mobile (Expo) | Expo Go / dev client, `EXPO_PUBLIC_API_URL=http://<ip-da-máquina>:8080/v1` |

Não há Mailpit nem RustFS locais: em dev o e-mail usa o mailer mock (o conteúdo aparece no log da API) e o S3 é o Floci, criado pelos Dev Services numa porta aleatória (a URL aparece no log e na Dev UI, `http://localhost:8080/q/dev-ui`). O PostgreSQL de dev também é dos Dev Services, em porta aleatória.

## 7. Segurança e LGPD

- HTTPS obrigatório em produção; HSTS no proxy.
- Senhas com **Argon2id**; tokens de convite, recuperação e refresh guardados **apenas como hash SHA-256**.
- Dados pessoais (CPF, telefone, e-mail, endereço) só aparecem para usuários com permissão de leitura do recurso.
- Logs da API **não** registram corpo de requisição de rotas de auth nem documentos/senhas.
- Registro do aceite dos termos de uso e política de privacidade no signup (`custom_user.terms_accepted_at`, `company.terms_version`; por enquanto a versão gravada é sempre `1`).
- Endpoint de exportação dos dados do tenant (JSON) planejado para v1.1; exclusão definitiva de tenant via processo manual na v1.
- Uploads: validação de tipo pelo conteúdo (magic bytes), limite de tamanho, nomes de arquivo gerados pela API (nunca usar o nome enviado como chave).

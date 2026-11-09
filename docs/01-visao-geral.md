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
                │ Admin (refine + MUI) │   │ Web (shadcn/ui)      │   │ Mobile (Expo / RN)   │
                │ admin.dominio.com.br │   │ app.dominio.com.br   │   │ iOS / Android        │
                └──────────┬───────────┘   └──────────┬───────────┘   └──────────┬───────────┘
                           │ HTTPS + JWT (CORS)       │ HTTPS + JWT (CORS)       │ HTTPS + JWT
                           └───────────────┬──────────┴───────────────┬──────────┘
                                           ▼                          ▼
                              ┌─────────────────────────────────────────────┐
                              │ API Go (echo)    api.dominio.com.br/v1      │
                              │ CORS, compressão, JWT (rate limit na CDN)   │
                              │ pgx + CRUD genérico (Spec) + histórico      │
                              └──────┬───────────────────┬──────────────┬───┘
                                     │ pgx (TLS)         │ S3 API       │ SMTP
                                     ▼                   ▼              ▼
                           ┌──────────────────┐ ┌────────────────┐ ┌───────────┐
                           │ PostgreSQL 18    │ │ RustFS / R2 /  │ │ Provedor  │
                           │ migrations SQL   │ │ MinIO / S3     │ │ de e-mail │
                           │ schema/empresa   │ │ imagens e docs │ └───────────┘
                           └──────────────────┘ └────────────────┘
```

Princípios:

1. **API única** para os três clientes; nenhum cliente acessa banco ou storage diretamente (exceto download via URL pública/assinada gerada pela API).
2. **Contrato OpenAPI gerado pela API** (`/openapi/v1.json`) descreve as rotas; os clientes declaram os próprios tipos (arquivo 02 §15.3).
3. **Stateless:** a API não guarda sessão em memória; pode escalar horizontalmente.
4. **Isolamento de tenant:** as empresas nas mesmas tabelas, cada linha com o seu `tenant_id`, sob row level security do PostgreSQL: a conexão leva o `app.tenant_id` da empresa do token, e o banco só mostra e só aceita as linhas dela; o tenant é o id da empresa (o CNPJ) (arquivo 02 §6.1, §18).
5. **Contexto da requisição:** o acesso ao banco, ao storage e aos serviços externos recebe o `context.Context` da requisição e é cancelado com ela ([02-api.md §3.2](02-api.md#32-modelo-de-execução)).

## 3. Estrutura do repositório

O repositório **não é um monorepo com workspaces**: cada pasta na raiz é um projeto independente, com suas próprias dependências, scripts e job de CI.

```
erp/
├── api/                     # API em Go (echo, pgx, sqlc), empresas sob row level security, migrations do Atlas; 02 §6
│   ├── cmd/decisao/         # o binário: servidor, jobs e seed-demo
│   ├── internal/            # core (CRUD genérico, JSON, JWT...), tenancy e os módulos
│   ├── db/                  # migrations (public e tenant) e consultas do sqlc (03)
│   ├── Dockerfile           # build no golang:trixie, execução no debian:trixie-slim
│   ├── docker-compose.yml   # local: PostgreSQL 18 e a API (§6)
│   └── docker-compose.prod.yml  # produção: PostgreSQL 18 e a API, S3 externo (§6)
├── admin/                   # refine.dev + React + MUI (Vite), npm (05)
├── frontend/                # web: React 19, Vite, Tailwind 4 e shadcn/ui, npm (06)
├── website/                 # site institucional (Hugo)
├── app/                     # (previsto) mobile Expo, a partir de examples/mobile/, npm (07)
├── examples/                # referências fora do build (somente leitura)
│   ├── mobile/              # template Soft UI Pro React Native (base do app/)
│   ├── website/             # template de origem do website/
│   └── dfe/                 # serviço de documentos fiscais (planejamento da emissão fiscal, fora da v1)
├── docs/                    # esta especificação, DECISIONS.md e DEPRECATED.md
│   └── branding/            # logotipos e ícones reais da decisao.net (fonte das cópias em admin/public e frontend/public)
└── .github/workflows/       # um workflow por projeto, filtrado pela pasta (api/**, admin/**, ...)
```

- Gerenciador JS: **npm** em cada projeto (`package-lock.json` próprio). Por enquanto não há `packages/`, pnpm workspaces nem Turborepo; se o código compartilhado crescer, a unificação pode ser reavaliada e registrada em `DECISIONS.md`.
- Cada cliente tem o seu código compartilhado, sem pacote comum:
  - `src/shared/`: validadores (CPF, CNPJ alfanumérico, CEP, GTIN); no frontend também formatadores (BRL, datas), máscaras, schemas zod e labels pt-BR;
  - o cliente HTTP com refresh de token: `src/api/client.ts` no frontend e `src/dataProvider.ts` no admin.
- O código de `src/shared/` é duplicado entre os clientes e deve manter os **mesmos casos de teste** (§5.3). Ao alterar um validador, alterar nos três.
- **Previsto:** script `npm run gen:api` em cada cliente, que lê o contrato servido pela API em `/openapi/v1.json` (ver [02-api.md §15](02-api.md#15-openapi-e-scalar-ui)) e gera `src/api/schema.d.ts` com `openapi-typescript`. O CI de cada cliente roda quando `api/internal/docs/openapi.json` muda e falha se o arquivo gerado estiver desatualizado.

## 4. Stack e versões

Usar a **versão estável mais recente** de cada item na data de geração, respeitando o mínimo abaixo.

| Camada | Tecnologia | Versão mínima |
|--------|-----------|---------------|
| Linguagem API | Go (versão fixada em `api/mise.toml` e no `go.mod`) | 1.27 |
| Framework | echo (CORS, gzip, limite do corpo e captura de panics pelos middlewares) com as operações do huma (input e output tipados, validação, erros RFC 9457, OpenAPI gerado), binário estático na imagem `debian:trixie-slim` | echo v5, huma v2 |
| Modelo de execução | goroutines do `net/http`; o contexto da requisição cancela as consultas | — |
| Persistência | pgx/v5 (`pgxpool`) com PostgreSQL, SQL escrito à mão e consultas fixas do sqlc (`api/db/queries`); CRUD genérico pelos `Spec` (`internal/core/model.go` + `resource.go`); decimais `shopspring/decimal`; validação `go-playground/validator` | pgx 5 |
| Multi-tenant | `tenant_id` nas tabelas de empresa e row level security forçada, pelo `app.tenant_id` da conexão (02 §6) | — |
| Auditoria e lixeira | Histórico da API (`audit_revision` + `audit_record`, gravado pela transação da requisição, `internal/core/audit.go`) | — |
| Migrações | Diretório versionado do Atlas em `api/db/migrations/`, aplicado pelo serviço `migrate` antes da API (02 §18.1) | Atlas |
| Autenticação | JWT RS256 (`golang-jwt`); senhas Argon2id (`x/crypto/argon2`), bcrypt antigo aceito | estável mais recente |
| OpenAPI | Gerado pelo huma a partir dos tipos Go das operações e servido em `/openapi/v1.json` + Scalar UI (dev e produção) | huma v2 |
| Banco | PostgreSQL | 18 (tem `uuidv7()` nativo) |
| Storage | `minio-go` (S3 compatível, URLs pré-assinadas) | v7 |
| Imagens | `disintegration/imaging` e `x/image/webp` (JPEG, PNG, WebP) | — |
| E-mail | `net/smtp` da biblioteca padrão (STARTTLS) | — |
| Rate limit | Regras de rate limiting da CDN, fora da API (02 §8.3) | — |
| Relatórios PDF | Gerador próprio (`api/internal/reports/pdf.go`, Helvetica padrão, sem dependência) | — |
| Build | Go (`go build`, `go test`, `go vet`, `gofmt`) | — |
| Frontend admin | React, refine (`@refinedev/core`, `@refinedev/mui`, `@refinedev/react-router-v6`), MUI, i18next, react-imask | Hoje React 18, refine 4, MUI 6 (05 §3); previsto React 19, refine 5, MUI 7 |
| Frontend web | React 19, Vite 7, TypeScript, Tailwind 4, shadcn/ui (Radix), React Router 7, TanStack Table, react-intl, layout do exemplo dashboard do shadcn (06) | — |
| Mobile (previsto) | Template Soft UI Pro React Native (`examples/mobile/`): Expo, React Native, React Navigation 7 (drawer + stack) | SDK 53 do template; atualizar para o estável mais recente se não quebrar o template |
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

| Conceito | Banco | Go | JSON |
|----------|-------|----|------|
| ID | `UUID` (v7) | `uuid.UUID` (google/uuid; `core.NewID()`, v7) | string |
| Tenant | `tenant_id VARCHAR(14)` nas tabelas de empresa, FK para `company.id` (CNPJ ou CPF) | `string` (claim `tid` do token) | não vai no corpo (vem do token) |
| Dinheiro | `NUMERIC(15,2)` | `decimal.Decimal` (shopspring, escala 2) | string `"1234.50"` (`core.Scaled`) |
| Quantidade | `NUMERIC(15,4)` | `decimal.Decimal` (escala 4) | string `"2.5000"` |
| Percentual | `NUMERIC(7,4)` | `decimal.Decimal` (escala 4) | string `"12.5000"` (= 12,5%) |
| Data e hora | `TIMESTAMPTZ` (UTC) | `time.Time` (microssegundos) | ISO 8601 `"2026-10-20T13:00:00Z"` (`core.Instant`) |
| Data | `DATE` | `core.Date` | `"2026-10-20"` |
| Enum | `TEXT` + `CHECK` | `string` com os valores de `internal/util/enums.go` (`snake_case`) | string `"in_progress"` |
| Caminho de arquivo | `TEXT` (chave do objeto no bucket) | `string` | `imagePath` + campo derivado `imageUrl` |

- Fuso de exibição: `America/Sao_Paulo`. A API grava sempre em UTC; filtros por data (`dateFrom`, `dateTo`) são interpretados no fuso da empresa (`companies.timezone`).
- Formatação na interface: moeda `R$ 1.234,50`, data `20/10/2026`, documentos com máscara (`000.000.000-00`, `00.000.000/0000-00`, `00000-000`).

### 5.3 Documentos brasileiros

- **CPF:** 11 dígitos, validação dos dígitos verificadores.
- **CNPJ:** 14 caracteres. A partir de julho de 2026 a Receita Federal emite **CNPJ alfanumérico** (12 primeiros caracteres `[0-9A-Z]`, 2 dígitos verificadores numéricos, cálculo módulo 11 usando o valor ASCII − 48 de cada caractere). O validador deve aceitar os dois formatos. Armazenar normalizado: sem pontuação, maiúsculo.
- **CEP:** 8 dígitos. Consulta de endereço via `GET /v1/utils/cep/{cep}` (a API faz proxy para BrasilAPI/ViaCEP com cache).
- **Consulta de CNPJ** no signup e no cadastro de parceiros: `GET /v1/utils/cnpj/{cnpj}` (proxy BrasilAPI) para pré-preencher razão social, nome fantasia e endereço.
- **UF:** `CHAR(2)`; **código IBGE do município:** `CHAR(7)`.
- Os validadores existem em Go (`api/internal/core/documents.go`: CNPJ, CPF, GTIN, CEP e UF) e em TypeScript (`src/shared/` de cada cliente) com os **mesmos casos de teste**.

### 5.4 Qualidade

- Go: `go test ./...` (row level security, retenção, contrato OpenAPI, relatórios, empresa de demonstração) sobre um PostgreSQL embarcado, `gofmt` e `go vet`, conferidos no CI (09).
- TS: ESLint + Prettier, `tsc --noEmit`, testes com Vitest (web/admin) e Jest (mobile).
- Commits no padrão Conventional Commits.
- CI (GitHub Actions, `.github/workflows/`, um workflow por projeto, em push na `main` filtrado pela pasta, e manual):
  - `api.yml` (push na `main` e PRs que alteram `api/**`): `gofmt -l`, `go vet ./...`, `atlas migrate validate`, `go test ./...` (com os binários do PostgreSQL embarcado em cache) e o build da imagem do `api/Dockerfile` (`linux/arm64`). Em push na `main`, a imagem vai para o Docker Hub como `<DOCKER_USER>/api:latest` e `:<sha>` (secrets `DOCKER_USER` e `DOCKER_TOKEN`), a tag que o servidor usa no `docker-compose.prod.yml` (`API_IMAGE`); um PR só faz o build.
  - `admin.yml` e `frontend.yml`: `npm install` e `npm run build` com `VITE_API_URL` dos secrets, e deploy no Cloudflare Pages. Não rodam lint, typecheck nem testes.
  - `website.yml`: build do Hugo e deploy no Cloudflare Pages.
  - **Previstos:** lint, typecheck e testes nos clientes, e a verificação do contrato OpenAPI.

## 6. Infraestrutura local

**Em dev**, a API precisa de um PostgreSQL 16+ e de um par de chaves RSA para o JWT. `api/docker-compose.yml` sobe o PostgreSQL 18 com os papéis `decisao` (dono) e `decisao_app` (o da API) de `docker/init.sql`, o `migrate` (Atlas e `decisao privileged`, 02 §18.1), a API com storage em memória e e-mail no log, e o pgAdmin 4 em modo desktop (sem login, só no loopback), com o banco já registrado e a senha do `decisao` num pgpass (`docker/pgadmin/servers.json`). O pgAdmin é só de dev: o compose de produção não o tem.

```shell
cd api
mkdir -p dev/jwt
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out dev/jwt/jwt-private.pem
openssl rsa -in dev/jwt/jwt-private.pem -pubout -out dev/jwt/jwt-public.pem
docker compose up --build                 # API em http://localhost:8080, pgAdmin em http://localhost:5050
```

Sem Docker para a API, com o banco do compose ou outro: `atlas migrate apply` como o dono e `decisao privileged` como superusuário, e depois `go run ./cmd/decisao` com `DATABASE_URL` (o `decisao_app`), `JWT_*_KEY_LOCATION`, as `S3_*` do RustFS do compose e `MAIL_MOCK=true` (api/README.md). A API não migra.

**Em produção**, `api/docker-compose.prod.yml` (projeto `decisao-go`) sobe três serviços: o PostgreSQL 18, o `migrate` e a API. Não há HAProxy, segunda instância, pgAdmin nem autoheal. O HTTPS, sempre com HTTP/2 (02 §18.4), fica de um destes dois jeitos:

- **na própria API:** `TLS_CERT_FILE` e `TLS_KEY_FILE` no `.env`, apontando para os PEM em `TLS_DIR` (montado em `/run/secrets/tls`), e `API_PORT=443`. O certificado renovado vale sem reiniciar;
- **num proxy ou CDN na frente**, que termina o TLS e encaminha para a porta `API_PORT` (padrão `8081`) em HTTP/1.1 ou h2c: as duas variáveis ficam vazias.

```shell
cd api
cp .env.prod.example .env                 # senhas do banco, API_DOMAIN, URLs, S3 e SMTP
mkdir -p jwt
openssl genrsa -out jwt/private.pem 2048 && openssl rsa -in jwt/private.pem -pubout -out jwt/public.pem
sudo chown -R 1654 jwt                    # o usuário app da imagem lê as chaves
docker compose -f docker-compose.prod.yml pull api     # a imagem do CI (API_IMAGE); ou up -d --build
docker compose -f docker-compose.prod.yml up -d
docker compose -f docker-compose.prod.yml run --rm api seed-demo   # opcional: empresa de demonstração (08 §4)
```

| Serviço | Imagem | Detalhes |
|---------|--------|----------|
| `database` | `postgres:18` | Volume `pgdata`; porta só em `127.0.0.1` (`DB_PORT`, padrão `5433`; backup, `psql`); `docker/init-prod.sh` cria, no primeiro start, o papel `DB_USERNAME` (dono do database `DB_NAME`, roda as migrations) e o `DB_APP_USERNAME` (o da API, só com as linhas), nenhum superusuário |
| `migrate` | `API_IMAGE` | roda uma vez a cada `up`: `atlas migrate apply` como `DB_USERNAME` e `decisao privileged` como o superusuário `postgres` (02 §18.1); a API espera ele terminar |
| `api` | `API_IMAGE` (`<DOCKER_USER>/api:latest`, publicada pelo `api.yml`; ou construída do `Dockerfile` com `--build`) | `mem_limit: 512m`, `restart: unless-stopped`, `stop_grace_period: 30s` (o SIGTERM termina as requisições em andamento), `STORAGE_BACKEND=s3`, `CORS_ENABLED=true`, chaves do JWT montadas de `JWT_DIR` em `/run/secrets/jwt`, logs `json-file` com rotação |

- O `.env` (fora do git e da imagem) traz `POSTGRES_PASSWORD`, `DB_PASSWORD`, `DB_APP_USERNAME`, `DB_APP_PASSWORD`, `API_DOMAIN`, `WEB_URL`, `ADMIN_URL`, `S3_*` e `SMTP_*`; o compose recusa subir sem os obrigatórios. O modelo é `api/.env.prod.example`.
- **`API_DOMAIN` (obrigatório desde o PR #9):** o nome pelo qual a API é chamada, por exemplo `api.decisao.net` (vários separados por vírgula, sem `https://`, porta nem caminho). A API responde `403 forbidden_host` a qualquer outro `Host` (02 §3), menos os `/health*`. Antes do primeiro deploy com essa versão:
  1. acrescente `API_DOMAIN=<domínio da API>` ao `.env` do servidor; sem ela, `docker compose up` para com `set API_DOMAIN in .env`;
  2. confira que o nome é o mesmo do `VITE_API_URL` do admin e do frontend e do certificado TLS;
  3. se um proxy ou CDN na frente trocar o `Host` (um *origin rule* com *host header override*, ou um proxy que encaminha para o nome interno do servidor), ponha também esse nome na lista;
  4. depois do `up -d`, `curl -s -o /dev/null -w '%{http_code}' https://<domínio>/v1/enums` responde `401` (chegou à API) e o mesmo pelo IP do servidor responde `403`.
  Um valor errado não impede a API de subir: todas as rotas, fora os `/health*`, passam a responder `403`, então o healthcheck do container continua verde.
- **Certificado do Let's Encrypt na API:** o certbot grava em `/etc/letsencrypt/live/<domínio>/` links simbólicos para arquivos só do root, que o usuário `app` (uid 1654) não lê. Um deploy hook copia o par para `TLS_DIR` com o dono certo, a cada emissão e renovação:

  ```shell
  sudo certbot certonly --standalone -d api.decisao.net \
    --deploy-hook 'install -o 1654 -m 0644 $RENEWED_LINEAGE/fullchain.pem /srv/decisao/api/tls/ && install -o 1654 -m 0600 $RENEWED_LINEAGE/privkey.pem /srv/decisao/api/tls/'
  ```

  (`--standalone` usa a porta 80 só durante a emissão; com a API na 443, a renovação do certbot funciona sem pará-la.) O `tls/`, como o `jwt/`, fica fora do git e da imagem.
- O storage em produção é um S3 externo (AWS, R2, B2, MinIO...; variáveis `S3_*`, 02 §4, com `S3_ENDPOINT` sempre informado); o compose de produção não sobe RustFS nem Mailpit.
- As migrations rodam no serviço `migrate`, antes da API; na partida, a API só sincroniza o catálogo de permissões com o código.
- O banco usa **dois papéis**: o dono, que roda as migrations, e o da API, só com `select`, `insert`, `update` e `delete`, que não desliga a row level security (arquivo 03 §13).
- **Migração de um banco de schema por empresa (antes do PR #16):** o baseline do Atlas exige um banco vazio, e não há conversão dos dados. Um deploy dessa versão sobre um volume antigo precisa de um volume novo (o `init-prod.sh` só roda no primeiro start) e de `DB_APP_USERNAME` e `DB_APP_PASSWORD` no `.env`.
- 512 MB por instância é o teto (`mem_limit`); a API usa o limite do container para o GC (`GOMEMLIMIT` a 80%) e fica bem abaixo dele.

### Portas padrão de desenvolvimento

| Serviço | URL |
|---------|-----|
| API | http://localhost:8080/v1 |
| Documentação da API (Scalar UI, dev e produção) | http://localhost:8080/docs |
| Contrato OpenAPI | http://localhost:8080/openapi/v1.json |
| Health | http://localhost:8080/health (`/live`, `/ready`) |
| pgAdmin (só dev) | http://localhost:5050 |
| Admin | http://localhost:5173 |
| Web | http://localhost:5174 |
| Mobile (Expo) | Expo Go / dev client, `EXPO_PUBLIC_API_URL=http://<ip-da-máquina>:8080/v1` |

Em dev, as imagens (foto do usuário, produtos, logo) vão para o **RustFS** do `api/docker-compose.yml` (S3 em `:9000`, console em http://localhost:9001, usuário e senha `rustfsadmin`). O serviço `storage-init` cria o bucket `erp-files` com leitura sem assinatura, e a API devolve as URLs por `S3_PUBLIC_BASE_URL=http://localhost:9000/erp-files`, que o navegador abre direto. O `STORAGE_BACKEND=memory` fica só para os testes automatizados: as URLs dele (`memory://`) não abrem no navegador. Não há Mailpit: o e-mail usa o mailer mock (`MAIL_MOCK=true`, o conteúdo aparece no log da API).

## 7. Segurança e LGPD

- HTTPS obrigatório em produção; HSTS no proxy.
- Senhas com **Argon2id**; tokens de convite, recuperação e refresh guardados **apenas como hash SHA-256**.
- Dados pessoais (CPF, telefone, e-mail, endereço) só aparecem para usuários com permissão de leitura do recurso.
- Logs da API **não** registram corpo de requisição de rotas de auth nem documentos/senhas.
- Registro do aceite dos termos de uso e política de privacidade no signup (`custom_user.terms_accepted_at`, `company.terms_version`; por enquanto a versão gravada é sempre `1`).
- Endpoint de exportação dos dados do tenant (JSON) planejado para v1.1; exclusão definitiva de tenant via processo manual na v1.
- Uploads: validação de tipo pelo conteúdo (magic bytes), limite de tamanho, nomes de arquivo gerados pela API (nunca usar o nome enviado como chave).

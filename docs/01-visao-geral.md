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

O ERP tem **duas soluções**, desenvolvidas juntas sobre o mesmo contrato `/v1` (DECISIONS.md, "Duas soluções"):

- **decisao.net**: a API Go (`api/`) e os clientes separados (`frontend/`, `admin/`, `website/`, o app `mobile/` e o app `desktop/`), o desenho abaixo;
- **taligent.com.br**: um monólito Django (`one/`) com a API `/v1`, o site, a web dos usuários e o painel da plataforma no mesmo projeto, servidos pelo mesmo processo (gunicorn), com PostgreSQL 18, Redis e os workers do Celery.

```
                ┌──────────────────────┐   ┌──────────────────────┐   ┌──────────────────────┐
                │ Admin (refine + MUI) │   │ Web (shadcn/ui)      │   │ Mobile (Expo / RN)   │
                │ admin.decisao.net    │   │ app.decisao.net      │   │ iOS / Android        │
                └──────────┬───────────┘   └──────────┬───────────┘   └──────────┬───────────┘
                           │ HTTPS + JWT (CORS)       │ HTTPS + JWT (CORS)       │ HTTPS + JWT
                           └───────────────┬──────────┴───────────────┬──────────┘
                                           ▼                          ▼
                              ┌─────────────────────────────────────────────┐
                              │ API Go (fiber)   api.decisao.net/v1         │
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
4. **Isolamento de tenant:** as empresas nas mesmas tabelas, cada linha com o seu `tenant_id`, e toda consulta da API filtra pelo `tenant_id` da empresa do token (guardado nos testes por `core.TenantGuard`); as FKs compostas recusam uma referência a outra empresa; o tenant é o id da empresa (o CNPJ) (arquivo 02 §6.1, §18).
5. **Contexto da requisição:** o acesso ao banco, ao storage e aos serviços externos recebe o contexto da requisição, que o fiber nunca cancela: uma requisição vai até o fim mesmo se o cliente desistir ([02-api.md §3.2](02-api.md#32-modelo-de-execução)).

## 3. Estrutura do repositório

O repositório **não é um monorepo com workspaces**: cada pasta na raiz é um projeto independente, com suas próprias dependências, scripts e job de CI.

```
erp/
├── api/                     # decisao.net: API em Go (fiber, pgx, sqlc), empresas filtradas por tenant_id, migrations do Atlas; 02 §6
│   ├── cmd/decisao/         # o binário: servidor, jobs e seed-demo
│   ├── internal/            # core (CRUD genérico, JSON, JWT...), tenancy e os módulos
│   ├── db/                  # migrations (public e tenant) e consultas do sqlc (03)
│   ├── Dockerfile           # build no golang:trixie, execução no debian:trixie-slim
│   ├── docker-compose.yml   # local: PostgreSQL 18 e a API (§6)
│   └── docker-compose.prod.yml  # produção: PostgreSQL 18 e a API, S3 externo (§6)
├── admin/                   # refine.dev + React + MUI (Vite), npm (05)
├── frontend/                # web: React 19, Vite, Tailwind 4 e shadcn/ui, npm (06)
├── website/                 # site institucional (Hugo)
├── one/                     # taligent.com.br: o monólito Django (API /v1 com DRF, e depois o site, a web e o painel)
├── mobile/                  # app Expo da decisao.net, a partir de examples/mobile/, npm (07)
├── desktop/                 # app Lazarus (Windows) da decisao.net, offline first com SQLite (12)
├── examples/                # referências fora do build (somente leitura)
│   ├── mobile/              # template Soft UI Pro React Native (base do mobile/)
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
- **Previsto:** script `npm run gen:api` em cada cliente, que lê o contrato servido pela API em `/openapi/v1.json` (ver [02-api.md §15](02-api.md#15-openapi-e-scalar-ui)) e gera `src/api/schema.d.ts` com `openapi-typescript`. O CI de cada cliente lê o documento de uma API de pé e falha se o arquivo gerado estiver desatualizado.

## 4. Stack e versões

Usar a **versão estável mais recente** de cada item na data de geração, respeitando o mínimo abaixo.

| Camada | Tecnologia | Versão mínima |
|--------|-----------|---------------|
| Linguagem API | Go (versão fixada em `api/mise.toml` e no `go.mod`) | 1.27 |
| Framework | fiber (fasthttp) com as rotas por `core.Router`, middlewares de CORS, gzip, request id e captura de panics, erros RFC 9457 (`core.ErrorHandler`); binário estático na imagem `debian:trixie-slim` | fiber v3 |
| Modelo de execução | o pool de workers do fasthttp; o contexto da requisição não é cancelado | — |
| Persistência | pgx/v5 (`pgxpool`) com PostgreSQL, SQL escrito à mão e consultas fixas do sqlc (`api/db/queries`); CRUD genérico pelos `Spec` (`internal/core/model.go` + `resource.go`); decimais `shopspring/decimal`; validação `go-playground/validator` | pgx 5 |
| Multi-tenant | `tenant_id` nas tabelas de empresa, à frente das chaves e FKs, e em toda consulta (02 §6) | — |
| Auditoria e lixeira | Histórico da API (`audit_revision` + `audit_record`, gravado pela transação da requisição, `internal/core/audit.go`) | — |
| Migrações | `api/db/schema.sql` como fonte da verdade; o Atlas escreve as migrations em `api/db/migrations/`, e a API as aplica ao subir (02 §18.1) | Atlas |
| Autenticação | JWT RS256 (`golang-jwt`); senhas Argon2id (`internal/argon2`, do `x/crypto/argon2`), bcrypt antigo aceito | estável mais recente |
| OpenAPI | Montado das rotas ao subir (o CRUD de cada `Spec` gerado, o resto em `internal/docs/custom.json`) e servido em `/openapi/v1.json` + Scalar UI (dev e produção) | 3.1 |
| Banco | PostgreSQL | 18 (tem `uuidv7()` nativo) |
| Storage | `minio-go` (S3 compatível, URLs pré-assinadas) | v7 |
| Imagens | `disintegration/imaging` e `x/image/webp` (JPEG, PNG, WebP) | — |
| E-mail | `net/smtp` da biblioteca padrão (STARTTLS) | — |
| Rate limit | Regras de rate limiting da CDN, fora da API (02 §8.3) | — |
| Relatórios PDF | Gerador próprio (`api/internal/reports/pdf.go`, Helvetica padrão, sem dependência) | — |
| Build | Go (`go build`, `go test`, `go vet`, `gofmt`) | — |
| Frontend admin | React 18, MUI 6, MUI X Data Grid, React Router 6 (05) | O painel da plataforma, sem refine desde a P2 (10) |
| Frontend web | React 19, Vite 7, TypeScript, Tailwind 4, shadcn/ui (Radix), React Router 7, TanStack Table, react-intl, layout do exemplo dashboard do shadcn (06) | — |
| Mobile (`mobile/`, decisao.net) | Template Soft UI Pro React Native (`examples/mobile/`): Expo, React Native, React Navigation 7 (drawer + stack) | Expo SDK 58, React Native 0.88 (New Architecture, sempre ligada), React 19.3, Reanimated 4 (07 §2.3) |
| Desktop (`desktop/`, decisao.net) | Lazarus/LCL, só as bibliotecas do FPC: SQLdb + SQLite, fphttpclient + OpenSSL 3, fpjson (12) | Lazarus 4.8, FPC 3.2.2, por ora 32 bits; SQLite 3.54, OpenSSL 3.5 LTS |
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

- Go: `go test ./...` (isolamento das empresas, retenção, contrato OpenAPI, relatórios, empresa de demonstração) sobre um PostgreSQL embarcado, `gofmt` e `go vet`, conferidos no CI (09).
- TS: ESLint (no mobile, o `eslint-config-expo`) + Prettier, `tsc --noEmit`, testes com Vitest (web/admin) e Jest (mobile).
- Commits no padrão Conventional Commits.
- CI (GitHub Actions, `.github/workflows/`, um workflow por projeto, em push na `main` filtrado pela pasta, e manual):
  - `api.yml` (push na `main` e PRs que alteram `api/**`): `gofmt -l`, `go vet ./...`, `go test ./...` (com os binários do PostgreSQL embarcado em cache) e o build da imagem do `api/Dockerfile` (`linux/arm64`). Em push na `main`, a imagem vai para o Docker Hub como `<DOCKER_USER>/api:latest` e `:<sha>` (secrets `DOCKER_USER` e `DOCKER_TOKEN`), a tag que o servidor usa no `docker-compose.prod.yml` (`API_IMAGE`); um PR só faz o build.
  - `admin.yml` e `frontend.yml`: `npm install` e `npm run build` com `VITE_API_URL` dos secrets, e deploy no Cloudflare Pages. Não rodam lint, typecheck nem testes.
  - `website.yml`: build do Hugo e deploy no Cloudflare Pages.
  - `mobile.yml` (push na `main` e PRs que alteram `mobile/**`): `tsc`, `expo lint` e os testes do Jest. Sem build: os do app são do EAS Build (07 §3). A `api.yml` confere que `mobile/src/api/openapi.ts` é igual ao do web.
  - **Previstos:** lint, typecheck e testes nos clientes, e a verificação do contrato OpenAPI.

## 6. Infraestrutura local

**Em dev**, com o [mise](https://mise.jdx.dev) (que instala o Go, o sqlc e o Atlas de `api/mise.toml`) e o Docker para o banco:

```shell
cd api
mise install
mise run dev      # PostgreSQL do compose, chaves JWT de dev, a API em http://localhost:8080, recompilada a cada mudança
mise run seed     # uma empresa de demonstração (senha senhademo1)
```

O `mise run dev` (`cmd/dev`) roda a API com storage em memória, e-mail no log e CORS ligado; uma escolha local (outra porta, o S3 do RustFS) vai em `api/dev/dev.env`. A API migra o banco ao subir. `mise run hooks`, na raiz, liga os git hooks (`.githooks`: o `check` antes do commit, os testes antes do push).

Tudo no Docker: `api/docker-compose.yml` sobe o PostgreSQL 18 com o papel `decisao` (dono, de `docker/init.sql`), a API com storage em memória e e-mail no log, e o pgAdmin 4 em modo desktop (sem login, só no loopback), com o banco já registrado e a senha do `decisao` num pgpass (`docker/pgadmin/servers.json`). O pgAdmin é só de dev: o compose de produção não o tem.

```shell
cd api
go run ./cmd/dev keys                     # dev/jwt/
docker compose up --build                 # API em http://localhost:8080, pgAdmin em http://localhost:5050
```

**Em produção**, `api/docker-compose.prod.yml` (projeto `decisao-go`) sobe o PostgreSQL 18, **duas réplicas da API** (`api` e `api-2`, a mesma imagem e as mesmas variáveis) e o **Caddy** na frente delas (`proxy`, `docker/caddy/`). Só o Caddy tem porta (`API_PORT`): ele reparte as requisições (`least_conn`), consulta o `/health/ready` de cada réplica a cada 2 s e não manda nada à que falha, e repete numa réplica a requisição que a outra recusou ao conectar. Assim a atualização troca uma réplica por vez sem parada, e uma imagem quebrada para na primeira, com a outra ainda servindo. Não há pgAdmin nem autoheal. O que o servidor precisa para duas réplicas:

- **Jobs:** cada um pega um advisory lock e roda numa réplica por vez (02 §12); as migrations, sob o seu lock, numa réplica por vez.
- **Cache de acessos** (60 s por membro, `core.Accesses`): uma mudança de papel, de membro ou de assinatura limpa o cache da réplica que a fez e, por `NOTIFY decisao_access` do PostgreSQL, o das outras na hora (cada réplica escuta numa conexão só sua, fora do pool).
- **Saída sem erro:** no SIGTERM a réplica responde `503` no `/health/ready` por `SHUTDOWN_DELAY` (5 s) ainda servindo, o Caddy a tira da roda, e só então ela para de aceitar conexões e termina as requisições em andamento (até 30 s; `stop_grace_period: 40s`).
- **Conexões:** `DATABASE_MAX_CONNECTIONS` (20) é por réplica, mais uma de cada que escuta as outras; todas juntas ficam abaixo do `max_connections` do PostgreSQL (100).
- **Memória:** 512 MB por réplica (`mem_limit`), mais o Caddy.
- **Uma terceira réplica:** mais um serviço como o `api-2` (`<<: *api`) e mais um upstream em `docker/caddy/proxy.caddy`. Num servidor só, réplicas não dão mais vazão (uma réplica já usa todos os núcleos): elas servem à troca sem parada; mais vazão é mais CPU, ou réplicas em outros servidores.

O HTTPS (a API fala só HTTP/1.1; 02 §18.4) fica com o Caddy, de um destes três jeitos (`PROXY_MODE` no `.env`, que escolhe `docker/caddy/<PROXY_MODE>.caddyfile`):

- **`tls`, no Caddy:** `TLS_CERT_FILE` e `TLS_KEY_FILE` no `.env`, apontando para os PEM em `TLS_DIR` (montado em `/run/secrets/tls`), e `API_PORT=443`. O Caddy fala HTTP/1.1 e HTTP/2 com os clientes. Um certificado renovado vale depois de `docker compose -f docker-compose.prod.yml exec proxy caddy reload --force --adapter caddyfile --config /etc/caddy/tls.caddyfile` (no `tls-client-ca`, o `tls-client-ca.caddyfile`; o deploy hook do certbot, abaixo, usa o do `.env`). Com o Cloudflare na frente, um **certificado de origem** dele (Origin CA, válido por até 15 anos, sem certbot) com o SSL em *Full (strict)*;
- **`tls-client-ca`:** o `tls` com o **Authenticated Origin Pulls**, para que só o Cloudflare chegue à API: a CA de origin pull do Cloudflare em `TLS_DIR` e `TLS_CLIENT_CA_FILE=/run/secrets/tls/<arquivo>` no `.env`, com a opção ligada no painel do Cloudflare (SSL/TLS → Origin Server) *antes* de reiniciar o Caddy, ou o Cloudflare, sem apresentar o certificado, recebe erro de handshake;
- **`http` (o padrão do compose, para um servidor sem certificado), num proxy ou CDN na frente**, que termina o TLS e encaminha para a porta `API_PORT` (padrão `8081`): as variáveis `TLS_*` ficam vazias. O Caddy só mantém o `X-Forwarded-For`, o `X-Forwarded-Proto` e o `X-Forwarded-Host` de quem está em `TRUSTED_PROXIES` (padrão: os endereços privados); de outro, põe os seus. Um proxy com endereço público entra nessa lista. O `CF-Connecting-IP` do Cloudflare passa sem mudança.

```shell
cd api
cp .env.prod.example .env                 # senhas do banco, API_DOMAIN, URLs, S3 e SMTP
mkdir -p jwt
openssl genrsa -out jwt/private.pem 2048 && openssl rsa -in jwt/private.pem -pubout -out jwt/public.pem
sudo chown -R 1654 jwt                    # o usuário app da imagem lê as chaves
docker compose -f docker-compose.prod.yml pull         # a imagem do CI (API_IMAGE) e o Caddy; ou up -d --build
docker compose -f docker-compose.prod.yml up -d
docker compose -f docker-compose.prod.yml run --rm api seed-demo   # opcional: empresa de demonstração (08 §4)
docker compose -f docker-compose.prod.yml run --rm -e PLATFORM_OPERATOR_PASSWORD='...' api \
  platform-operator --email voce@exemplo.com --name "Seu Nome"     # o primeiro operador do admin (05)
```

**As extensões do banco** (`pg_trgm`, `unaccent`, de `db/prelude.sql`): o usuário da API as cria sozinho quando é o dono do database, como o `docker/init-prod.sh` o faz num volume novo. Num database que ele não é dono (um volume de antes desse script), a API não sobe com `permission denied to create extension`: crie-as uma vez como superusuário, e a API passa a pular as duas (`if not exists`):

```sh
docker compose -f docker-compose.prod.yml exec database psql -U postgres -d decisao \n  -c "create extension if not exists pg_trgm" -c "create extension if not exists unaccent"
```

Ou torne o usuário da API o dono: `alter database decisao owner to decisao`.

**A atualização da API é automática.** Um push na `main` testa, constrói e publica a imagem (`api.yml`); no servidor, o cron roda `docker/update.sh` a cada 5 minutos, que baixa `API_IMAGE` e, só quando a imagem mudou, recria as réplicas uma por vez (o banco não é tocado), cada uma esperando o healthcheck, enquanto o Caddy manda as requisições à outra. A primeira réplica nova aplica as migrations ao subir, com a antiga ainda servindo: uma migration precisa servir também ao código anterior (só acrescentar: uma tabela, uma coluna opcional). Uma vez, no servidor (a pasta do compose em `/srv/decisao/api`; outra pasta, troque-a no caminho de `docker/decisao-update.cron`):

```shell
sudo install -m 644 docker/decisao-update.cron /etc/cron.d/decisao-update   # o cron lê sozinho, sem reload
grep decisao-update /var/log/syslog   # o que cada execução fez (só escreve quando atualiza ou falha)
journalctl -t decisao-update          # o mesmo, num servidor sem /var/log/syslog
```

- Uma imagem nova que não fica saudável em 2 minutos faz a execução falhar na primeira réplica (a mensagem vai para o syslog, com a tag `decisao-update`), e a outra continua servindo a imagem antiga. Uma execução que começa com a anterior ainda em andamento sai sem fazer nada (`flock`). Para voltar a uma versão boa: `API_IMAGE=<DOCKER_USER>/api:<sha do commit>` no `.env` (o CI marca cada imagem também pelo commit) e `./docker/update.sh`. Voltar para antes de uma migration exige que o código antigo aceite o schema novo: uma migration que só acrescenta (uma tabela, uma coluna opcional) em geral é aceita; uma que remove, renomeia ou torna obrigatória uma coluna não é.
- Depois de uma atualização, as imagens sem tag (as substituídas) são apagadas com `docker image prune`, de todo o servidor.
- Só a imagem se atualiza sozinha: uma mudança nos arquivos do servidor (`docker-compose.prod.yml`, o `.env`, `docker/`) continua à mão, seguida de `./docker/update.sh` (o `up -d` recria, uma por vez, as réplicas cuja configuração mudou). Uma mudança em `docker/caddy/` vale com `docker compose -f docker-compose.prod.yml up -d proxy` e, para a configuração em si, o `caddy reload` acima.

| Serviço | Imagem | Detalhes |
|---------|--------|----------|
| `database` | `postgres:18` | Volume `pgdata`; porta só em `127.0.0.1` (`DB_PORT`, padrão `5433`; backup, `psql`); `docker/init-prod.sh` cria, no primeiro start, o papel `DB_USERNAME`, dono do database `DB_NAME` e não superusuário, com que a API conecta e migra |
| `api`, `api-2` | `API_IMAGE` (`<DOCKER_USER>/api:latest`, publicada pelo `api.yml`; ou construída do `Dockerfile` com `--build`) | As duas do bloco `x-api`, sem porta: `mem_limit: 512m`, `restart: unless-stopped`, `SHUTDOWN_DELAY=5S` e `stop_grace_period: 40s` (o SIGTERM sai da roda do Caddy e termina as requisições em andamento), `STORAGE_BACKEND=s3`, `CORS_ENABLED=true`, chaves do JWT montadas de `JWT_DIR` em `/run/secrets/jwt`, logs `json-file` com rotação |
| `proxy` | `caddy:2.11` | A porta `API_PORT`; `docker/caddy/<PROXY_MODE>.caddyfile` (`http`, `tls` ou `tls-client-ca`), que importa `proxy.caddy` (as réplicas e o healthcheck); `TLS_DIR` em `/run/secrets/tls`; volume `caddy-data` |

- O `.env` (fora do git e da imagem) traz `POSTGRES_PASSWORD`, `DB_PASSWORD`, `API_DOMAIN`, `WEB_URL`, `ADMIN_URL`, `S3_*` e `SMTP_*`; o compose recusa subir sem os obrigatórios. O modelo é `api/.env.prod.example`.
- **`API_DOMAIN` (obrigatório desde o PR #9):** o nome pelo qual a API é chamada, por exemplo `api.decisao.net` (vários separados por vírgula, sem `https://`, porta nem caminho). A API responde `403 forbidden_host` a qualquer outro `Host` (02 §3), menos os `/health*`. Antes do primeiro deploy com essa versão:
  1. acrescente `API_DOMAIN=<domínio da API>` ao `.env` do servidor; sem ela, `docker compose up` para com `set API_DOMAIN in .env`;
  2. confira que o nome é o mesmo do `VITE_API_URL` do admin e do frontend e do certificado TLS;
  3. se um proxy ou CDN na frente trocar o `Host` (um *origin rule* com *host header override*, ou um proxy que encaminha para o nome interno do servidor), ponha também esse nome na lista;
  4. depois do `up -d`, `curl -s -o /dev/null -w '%{http_code}' https://<domínio>/v1/enums` responde `401` (chegou à API) e o mesmo pelo IP do servidor responde `403`.
  Um valor errado não impede a API de subir: todas as rotas, fora os `/health*`, passam a responder `403`, então o healthcheck do container continua verde.
- **Certificado do Let's Encrypt no Caddy** (`PROXY_MODE=tls` ou `tls-client-ca`): o certbot grava em `/etc/letsencrypt/live/<domínio>/` links simbólicos fora do `TLS_DIR`. Um deploy hook copia o par para `TLS_DIR` e recarrega o Caddy, a cada emissão e renovação:

  ```shell
  sudo certbot certonly --standalone -d api.decisao.net \
    --deploy-hook 'install -m 0644 $RENEWED_LINEAGE/fullchain.pem /srv/decisao/api/tls/ && install -m 0600 $RENEWED_LINEAGE/privkey.pem /srv/decisao/api/tls/ && cd /srv/decisao/api && docker compose -f docker-compose.prod.yml exec -T proxy caddy reload --force --adapter caddyfile --config /etc/caddy/$(sed -n "s/^PROXY_MODE=//p" .env).caddyfile'
  ```

  (`--standalone` usa a porta 80 só durante a emissão; com o Caddy na 443, que não abre a 80, a renovação do certbot funciona sem pará-lo.) O `tls/`, como o `jwt/`, fica fora do git e da imagem.
- **Produção: `PROXY_MODE=tls-client-ca` atrás do Cloudflare** (o padrão de `.env.prod.example` nas duas soluções). O Cloudflare em *Full* já fala HTTPS com a origem (`PROXY_MODE=tls`), mas não confere o certificado dela (quem estiver no caminho se passa pelo servidor), e qualquer um chega à API pelo IP do servidor. Com *Full (strict)* e `tls-client-ca`, o Cloudflare só aceita um certificado válido para o nome da API, só o Cloudflare se conecta à origem, e o trecho é TLS 1.3 com a troca de chaves pós-quântica (X25519MLKEM768, padrão do Caddy 2.11). A troca é feita uma vez em cada servidor (`api/`, da decisao.net, e `one/`, da taligent.com.br, ficam em servidores e domínios diferentes), na pasta do compose, e só o passo 5 tira a API do ar, pelos segundos em que o Caddy é recriado:
  1. **Ponto de partida:** `grep -E '^(PROXY_MODE|API_PORT|TLS_)' .env` mostra `PROXY_MODE=tls`, `API_PORT=443` e os caminhos do certificado em `/run/secrets/tls`.
  2. **Um certificado que o *Full (strict)* aceita:**
     ```shell
     openssl x509 -in tls/fullchain.pem -noout -subject -issuer -enddate -ext subjectAltName
     ```
     Serve um certificado dentro da validade, com o nome da API (por exemplo `api.decisao.net`) no `subjectAltName`, emitido por uma CA pública (Let's Encrypt) ou pelo Cloudflare (`CloudFlare Origin SSL`). Senão, crie um certificado de origem (Cloudflare → SSL/TLS → Origin Server → *Create Certificate*, chave ECDSA, o nome da API; vale até 15 anos e dispensa o certbot), grave-o em `tls/fullchain.pem` e a chave em `tls/privkey.pem` (`chmod 600`) e recarregue o Caddy:
     ```shell
     docker compose -f docker-compose.prod.yml exec proxy caddy reload --force --adapter caddyfile --config /etc/caddy/tls.caddyfile
     ```
  3. **SSL/TLS do Cloudflare em *Full (strict)*.** Com o certificado do passo 2, nada para. Um `526` no domínio é o Cloudflare recusando o certificado: volte para *Full* e refaça o passo 2.
  4. **Authenticated Origin Pulls:** baixe a CA que assina o certificado de cliente do Cloudflare e depois ligue a opção (SSL/TLS → Origin Server). A origem em `tls` ignora o certificado que o Cloudflare passa a apresentar: nada muda ainda.
     ```shell
     curl -fsSL https://developers.cloudflare.com/ssl/static/authenticated_origin_pull_ca.pem -o tls/origin-pull-ca.pem
     ```
  5. **No servidor**, no `.env`: `PROXY_MODE=tls-client-ca` e `TLS_CLIENT_CA_FILE=/run/secrets/tls/origin-pull-ca.pem`; depois `docker compose -f docker-compose.prod.yml up -d proxy`. Faça num horário de pouco uso: até o Caddy novo subir, o Cloudflare responde `521`.
  6. **Conferir:**
     ```shell
     curl -s -o /dev/null -w '%{http_code}\n' https://api.decisao.net/v1/enums                     # 401: chegou à API pelo Cloudflare
     curl -sv --resolve api.decisao.net:443:<IP do servidor> https://api.decisao.net/v1/enums  # falha no handshake (certificate required): ninguém entra sem o Cloudflare
     docker compose -f docker-compose.prod.yml logs --tail 50 proxy
     ```
  7. **Para voltar:** `PROXY_MODE=tls` e `TLS_CLIENT_CA_FILE=` vazio no `.env`, e `docker compose -f docker-compose.prod.yml up -d proxy`. O Authenticated Origin Pulls e o *Full (strict)* podem ficar ligados.

  Com o certificado do Let's Encrypt, o deploy hook do certbot (acima) recarrega o Caddy com o `PROXY_MODE` do `.env`; com um `--config /etc/caddy/tls.caddyfile` fixo, a primeira renovação desligaria o TLS mútuo sem aviso. O Authenticated Origin Pulls *da zona* usa um certificado de cliente comum a todas as contas do Cloudflare: outra conta que aponte um domínio para o IP do servidor também passa no TLS mútuo. O `API_DOMAIN` ainda recusa outro `Host` (`403 forbidden_host`), mas a garantia completa é o Authenticated Origin Pulls *por hostname*, com um certificado de cliente próprio enviado ao Cloudflare e a CA dele em `TLS_CLIENT_CA_FILE`.
- O storage em produção é um S3 externo (AWS, R2, B2, MinIO...; variáveis `S3_*`, 02 §4, com `S3_ENDPOINT` sempre informado); o compose de produção não sobe RustFS nem Mailpit.
- A API aplica as migrations que faltam ao subir (sob um advisory lock: as réplicas que sobem juntas esperam a vez) e sincroniza o catálogo de permissões com o código.
- O banco usa **um papel**, o dono do database, sem superusuário, que roda as migrations e as consultas (arquivo 03 §13).
- **Migração de um banco de schema por empresa (antes do PR #16):** o baseline do Atlas exige um banco vazio, e não há conversão dos dados. Um deploy dessa versão sobre um volume antigo precisa de um volume novo (o `init-prod.sh` só roda no primeiro start).
- 512 MB por réplica é o teto (`mem_limit`); a API usa o limite do container para o GC (`GOMEMLIMIT` a 80%) e fica bem abaixo dele.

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

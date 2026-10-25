# 02 — API (ASP.NET Core 10)

A API fica em `api/` (ASP.NET Core 10, C# 14, EF Core 10). Ela substituiu a API Quarkus (removida em 2026-10-25; o código está no histórico do git) com o mesmo contrato: rotas, JSON, problem+json, cabeçalhos de paginação, permissões, revisões, lixeira e relatórios (DECISIONS). As diferenças de comportamento estão marcadas no texto.

## 1. Dependências (`api/src/Decisao.Api/Decisao.Api.csproj`)

Projeto `net10.0` com `Nullable` e `ImplicitUsings`, sem `Microsoft.AspNetCore.Mvc`: as rotas são **minimal APIs**. Todo acesso a banco, storage, SMTP e serviços externos é **assíncrono** (§3.2).

| Pacote | Uso |
|--------|-----|
| ASP.NET Core 10 (framework compartilhado) | Kestrel, roteamento, CORS, compressão (`ResponseCompression`), `IMemoryCache`, `BackgroundService` |
| `Npgsql.EntityFrameworkCore.PostgreSQL` 10, `Microsoft.EntityFrameworkCore.Relational`/`Design` 10 | EF Core com PostgreSQL 18; migrations **code first** (`Migrations/`, §6) |
| `Microsoft.IdentityModel.JsonWebTokens` | Emissão e validação do access token JWT RS256 (§5) |
| `Konscious.Security.Cryptography.Argon2` | Argon2id das senhas (§5.2) |
| `BCrypt.Net-Next` | Só verificação de hashes `$2…` antigos; senhas novas são Argon2id |
| `Microsoft.AspNetCore.OpenApi`, `Scalar.AspNetCore` | Contrato OpenAPI em `/openapi/v1.json` e Scalar UI em `/docs` (§15) |
| `AWSSDK.S3` 4 | Storage S3 compatível (§9) |
| `MailKit` | SMTP; os textos pt-BR ficam em `Mail/` (C#), sem motor de templates |
| `SkiaSharp` + `SkiaSharp.NativeAssets.Linux.NoDependencies` | Imagens: leitura de JPEG/PNG/WebP, orientação EXIF, redimensionamento (§9.3) |
| `QuestPDF` (licença Community) | Relatórios em PDF (§17) |
| Teste: `xunit`, `Microsoft.AspNetCore.Mvc.Testing`, `PdfPig`, `coverlet.collector` | Testes (§14 e arquivo 09); texto dos PDFs nos testes de relatório (§17.4) |

Não há cache de segundo nível, Polly, MediatR, AutoMapper nem FluentValidation: a validação é feita pelos atributos de `Core/Validation.cs` (§7.1).

## 2. Estrutura do projeto

O código fica no namespace `Decisao.Api`, com uma pasta por assunto. A infraestrutura compartilhada fica em `Core/`. As rotas são registradas no `Program.cs`, com o prefixo da versão no caminho (`/v1/...`, §3.1).

```
api/
├── Decisao.slnx
├── Dockerfile                     # imagem de produção (aspnet:10.0, §16)
├── docker-compose.yml             # dev: postgres 18, a API, rustfs e mailpit
├── docker/init.sql                # role e database da API (sem superusuário)
├── dev/jwt/                       # par de chaves RS256 só de dev e teste (fora do git; produção usa secrets, §4)
├── src/Decisao.Api/
│   ├── Program.cs                 # settings, serviços, pipeline HTTP e mapa de rotas
│   ├── Core/                      # base de todos os módulos:
│   │                              #   Settings (variáveis de ambiente, §4), Model/TenantModel/ChildModel (§7.1)
│   │                              #   Db (AppDb: query filters do tenant, histórico, locks, numeração, §6, §7, §10)
│   │                              #   Session (Tenant, Current, Accesses: permissões em cache, §5), Tenancy (§6.2)
│   │                              #   Security (Jwt, Authentication, Passwords, OpaqueTokens)
│   │                              #   Resource (Resource<T>, DocumentResource<T>: CRUD, lixeira, revisões, §8.1)
│   │                              #   Filters, Validation, Json, Http (ProblemMiddleware, request id, Pages), Problem (§8.2)
│   │                              #   Storage (IStorage, S3Storage, MemoryStorage, ImageProcessor, Images, §9)
│   │                              #   Documents (CNPJ, CPF, GTIN, CEP, UF), Hosting (Jobs, Health), Schema, Rls
│   │                              #   Checks (CHECK dos enums e faixas), TenantKeys (FKs com tenant_id, §6.1)
│   ├── Auth/                      # signup, signin, refresh, convites, empresa atual, Seeder (seed do tenant, §11)
│   ├── Users/                     # membros, convites, perfis e permissões
│   ├── Registers/                 # cadastros da F4 (cores, marcas, lojas, unidades, categorias, produtos, parceiros, pagamentos)
│   ├── Stock/, Purchases/         # estoque, transferências, inventário e compras (F5)
│   ├── Sales/, Finance/           # vendas, caixa e financeiro (F6); QuoteExpiry
│   ├── Service/                   # ordens de serviço (F7)
│   ├── Dashboard/                 # 04 §12.1
│   ├── Reports/                   # Report, Catalog (um relatório por classe), ReportEndpoints, ReportRenderer (§17)
│   ├── Mail/                      # Mail.cs: outbox, textos pt-BR, MailWorker (envio e limpeza, §12)
│   ├── Util/                      # /v1/utils (CEP, CNPJ, municípios) e /v1/enums
│   └── Migrations/                # Initial, TenantSecurity (catálogo de permissões), RemoveRowLevelSecurity, TenantForeignKeys, EnumChecks
└── tests/Decisao.Api.Tests/
    ├── Support/                   # ApiFactory (WebApplicationFactory + PostgreSQL embarcado), Api, Database
    ├── Auth/, Users/, Registers/, Stock/, Purchases/, Sales/, Finance/, Service/, Reports/, Util/, Mail/
    ├── Core/ProblemTest.cs        # problem+json e request id
    └── Tenancy/TenantIsolationTest.cs   # isolamento entre empresas (§6)
```

Ainda não há pasta para os anexos (§9.4). Cada módulo novo entra como uma pasta com `Models.cs`, `Resources.cs` (ou `Endpoints.cs`) e, quando há regras entre entidades, `Services.cs`.

Cada módulo segue um de dois padrões:

**Cadastro** (CRUD do `Resource<T>`, §8.1), como em `Registers/`:

```
Registers/
├── Models.cs        # class Product : TenantModel (EF Core; atributos de validação e de JSON)
└── Resources.cs     # class ProductResource : Resource<Product> (CRUD, trash, restore, revisions + ganchos)
```

**Documento com fluxo** (vendas, compras, OS, títulos, transferências, inventários):

```
Sales/
├── Models.cs        # SalesOrder (TenantModel), SalesOrderItem, SalesOrderPayment (ChildModel)
├── Resources.cs     # SalesOrderResource : DocumentResource<SalesOrder> (CRUD e ações complete, cancel, ...)
└── Services.cs      # regras, máquina de estados, estoque e financeiro na mesma transação
```

Regras:
- Consultas usam LINQ sobre o `AppDb`. Regras que envolvem várias entidades ficam no service, numa transação do `AppDb`.
- O isolamento entre empresas vem dos **query filters** do `AppDb` (§6): LINQ nunca filtra `tenant_id` à mão. **SQL escrito à mão** (relatórios, locks, numeração, jobs) compara `tenant_id` explicitamente; o `Sql.Rows` dos relatórios recusa uma consulta sem `@tenant`.
- Endpoints não contêm regra de negócio; delegam para o resource ou o service.

## 3. Configuração HTTP: CORS, compressão e middlewares

Pipeline do `Program.cs`, na ordem:

```csharp
app.UseResponseCompression();               // gzip e br para JSON, problem+json e CSV
app.UseMiddleware<ProblemMiddleware>();     // request id e exceções → problem+json (§8.2)
app.UseBodyLimit(settings.MaxBodyBytes);    // 413 acima de MAX_BODY_BYTES
if (builder.Configuration.GetValue("CORS_ENABLED", false)) app.UseCors();
app.UseMiddleware<Authentication>();        // lê o bearer token para o Current; recusa quando a rota exige
app.UseStatusCodePages(ProblemMiddleware.StatusPages);   // 404/405/415 sem corpo → problem+json
app.MapOpenApi("/openapi/{documentName}.json");
app.MapScalarApiReference("/docs", ...);
// /q/health, /q/health/live, /q/health/ready e as rotas /v1/*
```

- **CORS:** desligado até `CORS_ENABLED=true`. Ligado, a política padrão aceita as origens `ADMIN_URL` e `WEB_URL`, qualquer header e método, e expõe `Link`, `X-Total-Count`, `X-Request-Id`, `Content-Disposition` (nome do arquivo dos relatórios) e `Retry-After`. Desligado, um cliente de navegador só chama a API pela mesma origem: o admin em dev usa o proxy do Vite (`/api/*` → `http://localhost:8080`, `admin/vite.config.ts`). O admin publicado no Cloudflare Pages chama a API direto (`VITE_API_URL`), então em produção `CORS_ENABLED=true` e as origens precisam estar nas variáveis. O mobile não depende de CORS.
- **Compressão:** a resposta JSON, problem+json ou CSV é comprimida quando o cliente envia `Accept-Encoding: gzip` (ou `br`), também em HTTPS. **Não há `deflate`** (a API Quarkus aceitava). Imagens e PDFs não são recomprimidos. Não há descompressão de requisições.
- **Limite do corpo:** `MAX_BODY_BYTES` (padrão 11 MB), igual para JSON e upload, aplicado pelo `UseBodyLimit` logo depois do `ProblemMiddleware`. Um `Content-Length` acima do limite é recusado antes da leitura; um corpo chunked para no limite (o `MaxRequestBodySize` do Kestrel, ajustado por requisição). Os dois casos respondem `413 payload_too_large` em problem+json. O limite fica acima de `MAX_UPLOAD_BYTES` (10 MB) mais o envelope multipart, para que uma imagem de 10 a 11 MB receba o `413` do upload (§9), que informa o tamanho máximo do arquivo. Não há limite próprio, menor, para JSON.
- **Middlewares:** o `ProblemMiddleware` (request id e erros) e o `Authentication` (lê o token). A permissão é verificada no endpoint, pelo `Current.Require` (§5).
- **Proxy reverso:** o `ForwardedHeaders` **não está ligado**. A API ignora `X-Forwarded-For` e `Forwarded` e vê o IP do proxy na frente dela. O rate limit, que precisaria do IP real, fica na CDN (§8.3).
- **Request id** (`ProblemMiddleware`): usa o `X-Request-Id` do cliente quando é um token seguro (`[A-Za-z0-9._-]{1,64}`); senão gera um UUID. Toda resposta leva o `X-Request-Id`, inclusive as de rota inexistente e de falha de autenticação, e todo problem+json leva o mesmo valor em `requestId` (§8.2). O id ainda não vai para o escopo dos logs (§13).
- **Versão:** a resposta não leva `X-API-Version`; a versão está só no caminho (`/v1`).
- **Timeouts:** valem os padrões do Kestrel. Não há timeout de 30 s por requisição.

### 3.1 Versionamento

- Prefixo `/v1` no caminho de cada grupo de rotas (`Resource<Color>.Map<ColorResource>(app, "/v1/colors")`, `app.MapGroup("/v1/auth")`). Mudanças incompatíveis geram rotas em `/v2`; a v1 é mantida por no mínimo 6 meses após o lançamento da v2.
- Mudanças compatíveis (novo campo opcional, novo endpoint) entram na v1.
- Não há header `X-API-Version`: a versão é a do caminho.
- O contrato OpenAPI fica em `/openapi/v1.json` e a Scalar UI em `/docs` (dev e produção). Não há Swagger UI. Detalhes em §15.

### 3.2 Modelo de execução: async/await

A API usa o modelo **assíncrono do .NET** (`async`/`await` sobre o thread pool). Cada requisição roda como uma cadeia de `Task`s: enquanto espera banco, S3, SMTP ou HTTP, ela não ocupa thread.

- **Endpoints:** todo handler devolve `Task<IResult>`. Banco (`ToListAsync`, `SaveChangesAsync`, `NpgsqlCommand.ExecuteReaderAsync`), storage (`PutObjectAsync`), SMTP (MailKit `SendAsync`) e `HttpClient` são chamados com `await`.
- **Proibido:** `.Result`, `.Wait()` e `GetAwaiter().GetResult()` em código de requisição ou de job (bloqueiam uma thread do pool e, sob carga, causam fome de threads); `async void`; `Task.Run` para "tornar assíncrono" uma chamada de I/O.
- **Trabalho de CPU** (redimensionar imagem, gerar PDF) roda na própria requisição, limitado por `SemaphoreSlim` (`IMAGE_MAX_CONCURRENT`, `REPORT_MAX_CONCURRENT`), para não ocupar todas as threads do pool.
- **Concorrência limitada pelo pool de conexões:** o limite real é o pool do Npgsql (`DATABASE_MAX_CONNECTIONS`, padrão 20). Requisições a mais esperam uma conexão; passado `DATABASE_ACQUISITION_TIMEOUT` (padrão 5 s), a resposta é `503 service_unavailable` com `Retry-After: 1`.
- **Pool do Npgsql:** `NoResetOnClose=true` (sem `DISCARD ALL` a cada devolução: a sessão não guarda estado, já que não há RLS nem `set_config`), `MaxAutoPrepare=100` e `AutoPrepareMinUsages=5` (consultas repetidas viram prepared statements). No benchmark, isso reduziu pela metade as idas ao banco por requisição (DECISIONS).
- **Contexto da requisição:** `Tenant` e `Current` são serviços **scoped** (um por requisição), injetados no `AppDb` e nos endpoints. Não usar `AsyncLocal` nem estado estático por requisição.
- **Jobs:** um `BackgroundService` (`Jobs`) com um laço `Every(período, trabalho)` por tarefa (§12), todos assíncronos.

## 4. Configuração (variáveis de ambiente)

A API lê variáveis de ambiente (e, se existir, `appsettings.json`), pela classe `Core/Settings.cs`. Não há perfis: dev e teste mudam só as variáveis. Não há leitura de `.env`.

```dotenv
DATABASE_URL=Host=localhost;Port=5432;Database=decisao;Username=decisao;Password=decisao   # connection string do Npgsql
DATABASE_MAX_CONNECTIONS=20
DATABASE_ACQUISITION_TIMEOUT=5S             # espera por conexão do pool antes de 503
MIGRATE_AT_START=true                       # aplica as migrations EF na inicialização (§6)

WEB_URL=http://localhost:5174               # links de e-mail (convite, reset) e origem do CORS
ADMIN_URL=http://localhost:5173             # origem do CORS, com WEB_URL (§3)
CORS_ENABLED=false
MAX_UPLOAD_BYTES=10485760
MAX_BODY_BYTES=11534336                     # corpo máximo de qualquer requisição (11 MB, §3)

JWT_ISSUER=https://decisao.net/issuer
JWT_AUDIENCE=decisao-clients
JWT_PRIVATE_KEY_LOCATION=/run/secrets/jwt-private.pem   # RS256; em dev e teste: dev/jwt/jwt-private.pem
JWT_PUBLIC_KEY_LOCATION=/run/secrets/jwt-public.pem     # as chaves nunca entram na imagem
JWT_ACCESS_TTL_SECONDS=900                  # 15 min
REFRESH_TOKEN_TTL_DAYS=30
INVITE_TTL_HOURS=72
PASSWORD_RESET_TTL_MINUTES=30

STORAGE_BACKEND=s3                          # s3 | memory (testes)
S3_ENDPOINT=http://localhost:9000           # R2: https://<account_id>.r2.cloudflarestorage.com
S3_REGION=us-east-1                         # R2: auto
S3_BUCKET=erp-files
S3_ACCESS_KEY_ID=rustfsadmin
S3_SECRET_ACCESS_KEY=rustfsadmin
S3_FORCE_PATH_STYLE=true                    # RustFS/MinIO: true; R2: true funciona
S3_PUBLIC_BASE_URL=                         # se definido (CDN/domínio público), URLs são públicas; senão presigned
S3_PRESIGN_TTL_SECONDS=3600
IMAGE_MAX_CONCURRENT=4                      # processamentos de imagem simultâneos por instância

MAIL_MOCK=false                             # true: não envia, só registra (dev e testes)
SMTP_HOST=localhost
SMTP_PORT=1025
SMTP_USERNAME=
SMTP_PASSWORD=
SMTP_TLS=false
MAIL_FROM="decisao.net <nao-responda@decisao.net>"

REPORT_MAX_ROWS=20000                       # acima disso: 422 report_too_large (§17)
REPORT_TIMEOUT_SECONDS=60
REPORT_MAX_CONCURRENT=4                     # gerações de PDF simultâneas por instância

JOBS_ENABLED=true
EXTERNAL_LOOKUPS_ENABLED=true               # false: /utils/* responde 503 lookups_disabled sem chamar ninguém
BRASILAPI_URL=https://brasilapi.com.br/api
VIACEP_URL=https://viacep.com.br
IBGE_URL=https://servicodados.ibge.gov.br

ASPNETCORE_URLS=http://+:8080               # a imagem já define
Logging__LogLevel__Default=Information
```

## 5. Autenticação e autorização

### 5.1 Tokens

| Token | Formato | Duração | Armazenamento no servidor | No cliente |
|-------|---------|---------|---------------------------|-----------|
| Access | JWT **RS256** (`Microsoft.IdentityModel.JsonWebTokens`) | 15 min | não armazena | memória (web/admin) / SecureStore (mobile) |
| Refresh | opaco, 32 bytes aleatórios base64url | 30 dias, **rotativo** | `refresh_tokens.token_hash` (SHA-256) | `localStorage` (web/admin) ou SecureStore (mobile) |
| Convite | opaco 32 bytes | 72 h | `invitations.token_hash` | link no e-mail |
| Reset de senha | opaco 32 bytes | 30 min, uso único | `password_reset_tokens.token_hash` | link no e-mail |

Emissão e validação pela classe `Jwt` (`Core/Security.cs`), com a chave privada de `JWT_PRIVATE_KEY_LOCATION`, a pública de `JWT_PUBLIC_KEY_LOCATION`, o `JWT_ISSUER` e o `JWT_AUDIENCE`. Os tokens são compatíveis com os da API Quarkus (mesmas claims e chaves). Claims do access token:

```json
{
  "iss": "https://decisao.net/issuer",
  "aud": "decisao-clients",
  "sub": "0192f5e0-7c1a-7b3e-9a10-3c4d5e6f7a8b",   // users.id
  "upn": "maria@lojadamaria.com.br",
  "tid": "0192f5e0-....",                           // tenant = companies.id
  "mid": "0192f5e0-....",                           // company_users.id (membership)
  "groups": ["admin", "seller"],                    // roles do membro no tenant
  "sid": "0192f5e0-....",                           // família do refresh token (sessão)
  "iat": 1760965200,
  "exp": 1760966100,
  "jti": "0192f5e0-...."
}
```

- **Permissões não vão no token** (para não inflar e para refletir mudanças rápido). O `Accesses` carrega o `Access` da membership (perfis, permissões e lojas; SQL com `tenant_id`) e o guarda no `IMemoryCache` por 60 s, invalidado ao alterar roles/permissões. O endpoint verifica a **permissão** com `await current.Require("products.read")`. O membro com a role `owner` passa em todas.
- O `Require` também confere (pelo mesmo cache) que a membership `mid` continua `active` e a empresa não está suspensa; senão responde `403 membership_inactive`.
- **Rotação de refresh:** cada `POST /auth/refresh` revoga o token usado e emite outro na mesma `family_id`. Se um token **já revogado** for reapresentado (reuso), **revogar toda a família** (possível roubo) e retornar 401.
- Signout revoga a família atual. "Sair de todos os dispositivos" revoga todas as famílias do usuário.
- Troca de senha e reset revogam todas as famílias do usuário, exceto a atual (troca) ou todas (reset).

### 5.2 Senhas

- Argon2id (`Konscious.Security.Cryptography.Argon2`, classe `Passwords`), parâmetros: `m=19456 KiB, t=2, p=1` (recomendação OWASP), salt aleatório, PHC string em `users.password_hash`, no mesmo formato da API Quarkus (as senhas já gravadas continuam valendo). Hashes BCrypt (`$2…`) também são aceitos na verificação.
- Política: mínimo 8 caracteres, ao menos uma letra e um número; rejeitar se igual ao e-mail. Máximo 128.
- Bloqueio progressivo: após 5 falhas, `locked_until = now() + 15 min`. Resposta de login sempre genérica ("E-mail ou senha inválidos").
- `recover-password` sempre responde `202` mesmo se o e-mail não existir (evita enumeração).

### 5.3 Contexto da requisição

Não há um objeto de contexto com usuário, tenant, papéis e IP. Cada parte vem de um lugar:

- **Usuário, membership e empresa:** das claims do `JsonWebToken` injetado (`sub`, `mid`, `tid`).
- **Permissões:** o `Current` (scoped) carrega o `Access` da membership pelo `Accesses` (perfis, permissões e lojas, em cache de 60 s). O resource testa com `await Require("colors.create")` (`403 forbidden` se faltar); o dono passa em todas.
- **Empresa:** o `Tenant` (scoped) guarda a empresa do `tid`, que os query filters do `AppDb` usam (§6). `Tenancy.InCompany(db, companyId, work)` troca a empresa durante um trabalho, nos fluxos sem token da empresa (§6.2).
- **Request id, IP e user agent:** não ficam em contexto. O request id está no header `X-Request-Id` da resposta (§3). O IP e o user agent são lidos da requisição pelo serviço de auth e gravados só no `refresh_token` (o IP também no `password_reset_token`).

- O tenant **nunca** é aceito de header, query ou body — vem somente do token (ou, nos fluxos públicos de auth, do service que acabou de resolver a membership; §6.2).
- Rotas sem token recebem `401` (`unauthorized`, `token_expired`, `token_invalid`) do `Current.Require`; sem permissão, `403 forbidden` com a permissão no `detail`.

### 5.4 Fluxos

**Signup** (`POST /auth/signup`, público; rate limit na CDN, §8.3):
1. Valida usuário (nome, e-mail, senha, aceite dos termos) e empresa (CNPJ válido, razão social, nome fantasia, regime tributário, telefone, endereço opcional).
2. Se o CNPJ já existe → `409 company_already_registered`. Se o e-mail já existe → `409 email_already_registered` (o usuário deve fazer login e pedir convite ou criar a empresa por `POST /companies` autenticado — v1.1).
3. Numa transação só: grava `company` (o `id` é o CNPJ e passa a ser o tenant; `terms_version = '1'`, a versão atual dos termos) e `custom_user` (com `terms_accepted_at`); depois, dentro de `Tenancy.InCompany` (§6.2), o `Seeder` grava o **seed do tenant** (§11: perfis de sistema e permissões, unidades, contas, formas e condições de pagamento, plano de contas, sequências, loja Matriz e depósito), sem histórico, e a membership do dono com o perfil `owner` (e o `user_company`). Uma falha desfaz tudo. As configurações da empresa ainda são previstas.
4. Envia e-mail de boas-vindas (outbox) e retorna os tokens (mesma resposta do signin).

**Signin** (`POST /auth/signin`): `{ email, password, tenantId? }` (`tenantId` = id da empresa).
- Se o usuário tem uma única empresa ativa → emite tokens para ela.
- Se tem várias e `tenantId` não foi enviado → usa `custom_user.last_tenant_id` se ainda válido; senão a primeira em ordem alfabética. A resposta inclui `companies[]` para o cliente oferecer troca.
- `POST /auth/switch-tenant { tenantId }` emite novos tokens para outra empresa do mesmo usuário, numa sessão (família de refresh) nova, e **revoga a sessão atual**: o refresh token anterior deixa de valer, e o cliente passa a usar só os tokens da resposta. Empresa em que o usuário não tem vínculo ativo → `403 membership_inactive`.

**Convite** (`POST /users/invitations`, permissão `users.invite`): `{ email, name?, roleIds[], storeIds? }` → cria convite e envia e-mail com link `${WEB_URL}/auth/accept-invite?token=...`.
- `GET /auth/invitations/{token}` (público): retorna empresa, e-mail, se o e-mail já tem conta.
- `POST /auth/invitations/{token}/accept`: se o e-mail não tem conta, exige `{ name, password }` e cria o usuário; se tem, exige estar autenticado com aquele e-mail **ou** informar a senha. Cria `company_users` + roles e retorna tokens para o novo tenant.

**Recuperar senha:** `POST /auth/recover-password { email }` → e-mail com `${WEB_URL}/auth/change-password?token=...` (rota da aplicação web). `POST /auth/reset-password { token, newPassword }`.

**Trocar senha** (autenticado): `POST /auth/change-password { currentPassword, newPassword }`.

### 5.5 Admin

O painel admin chama `GET /auth/me` após o login e só permite acesso se `roles` contiver `admin` ou `owner`. A API **também** valida: rotas de administração (usuários, roles, empresa, configurações) exigem permissões que só as roles `owner`/`admin` têm por padrão.

## 6. Multi-tenant

### 6.1 Regra: um banco compartilhado, com `tenant_id`

- Todas as empresas ficam no mesmo database e no mesmo schema (`public`). O tenant é o **id da empresa**: o CNPJ (ou CPF) sem máscara, até 14 caracteres alfanuméricos (`company.id`, já preparado para o CNPJ alfanumérico). O claim `tid` do token leva esse id.
- **Toda tabela de empresa tem a coluna `tenant_id`** (`varchar(14)`, FK para `company`, `NOT NULL`). As entidades implementam `ITenantEntity` (pelas bases `TenantModel` e `ChildModel`, §7.1).
- **Leitura:** o `AppDb` registra em toda entidade `ITenantEntity` o query filter `e.TenantId == <empresa do token>`. Vale para toda consulta LINQ, inclusive `Find`, `Include` e contagens. Uma consulta sem empresa no contexto não enxerga nenhuma linha.
- **Escrita:** o `SaveChanges` do `AppDb` preenche o `tenant_id` das linhas novas com a empresa do contexto e recusa gravar linha de empresa sem empresa no contexto.
- **SQL escrito à mão** compara `tenant_id` explicitamente, porque não passa pelo query filter: relatórios (`Sql.Rows` recusa a consulta sem `@tenant` e passa o parâmetro), `AppDb.Lock<T>` (`select ... for update` com `and tenant_id = {1}`), `AppDb.NextNumber` (§10), `Accesses.Read` (permissões, §5) e o job `QuoteExpiry` (§12).
- **Tabelas globais**, sem `tenant_id`: `company`, `custom_user`, `permission`, `user_company`, `refresh_token`, `password_reset_token`, `invitation` e `email_outbox`. O histórico (`audit_revision`, `audit_record`) tem `tenant_id` nulo para as linhas globais (§7.2).
- **Chaves únicas de negócio começam por `tenant_id`:** `UNIQUE (tenant_id, sku)`. Duas empresas podem ter a cor `RED`.
- **Referências entre entidades** são serializadas como id (`"categoryId": "..."`). Há duas barreiras contra o id de um registro de outra empresa:
  - **na API:** o resource confere cada referência pelo `AppDb`, cujo query filter esconde as outras empresas (`ProductResource.Validate`: `Categoria não encontrada.` → `422 validation_error` no campo; membros e convites: `422 invalid_reference`). O mesmo vale para ids recebidos em DTOs de ações;
  - **no banco:** toda FK entre tabelas de empresa é composta, `(tenant_id, category_id) → product_category (tenant_id, id)` (migration `TenantForeignKeys`, `Core/TenantKeys.cs`). Uma referência que escape da API é recusada pelo PostgreSQL (`23503`) e responde `409` sem corpo (§8.2). Cada tabela referenciada ganha a chave única `ak_<tabela>_tenant_id_id`; as FKs mantêm o nome e a ação de exclusão do EF (uma FK anulável `NULL` não é conferida).
  - O EF continua mapeando as relações só pelo `id`. Uma migration que crie tabelas de empresa precisa terminar com `migrationBuilder.Sql(TenantKeys.Apply)`; o teste `EveryForeignKeyBetweenCompanyTablesHasTheTenant` falha se alguma FK entre tabelas de empresa ficar sem `tenant_id`.
- **Ids são globais:** o UUID v7 é a chave primária da tabela compartilhada. Por isso um `PUT /v1/colors/{id}` da empresa B com um id que já pertence à empresa A responde **`409` sem corpo** (a API Quarkus, com um schema por empresa, criava outra linha e respondia `201`). A linha de A não muda em nenhum dos casos.
- **Sem RLS:** a primeira versão desta API tinha row level security no PostgreSQL como segunda barreira. A migration `RemoveRowLevelSecurity` desfez as políticas: no benchmark, o `set_config` por conexão e as políticas triplicavam a CPU do banco (DECISIONS). O teste `TenantIsolationTest` (§14) garante que nenhuma tabela ficou sob política e que nenhum endpoint vaza dados.
- **Migrations:** EF Core code first. Com `MIGRATE_AT_START=true` (padrão), a API aplica as migrations pendentes antes de aceitar requisições (`Database.MigrateAsync()`); a tabela de controle é `__ef_migrations_history`. Uma migration nova é criada com `dotnet ef migrations add <Nome> --project src/Decisao.Api`. Não há migration por empresa: uma empresa nova é só um `INSERT`.
- O usuário do banco **não é superusuário** e não precisa criar schemas (`api/docker/init.sql`): é o dono do database.
- Jobs que percorrem empresas (§12) filtram ou trocam a empresa explicitamente.

### 6.2 Fluxos sem token

Signup, signin, aceite de convite, switch-tenant e reset de senha começam sem empresa no contexto e leem as tabelas globais. Para ler ou gravar dados de uma empresa (`membership`, `role`, o seed), o service usa `Tenancy.InCompany(db, companyId, work)`, que troca a empresa do `Tenant` do contexto (e, com ela, os query filters) durante o trabalho e volta à anterior no fim. Como é o mesmo banco, tudo cabe **numa transação só**: uma falha desfaz a empresa, o usuário e o seed juntos, sem compensação. As empresas de um usuário são listadas pela tabela global `user_company`.

- **Signup:** responde `409` se a empresa ou o e-mail já existem; grava empresa, usuário, vínculo e seed (§11) na mesma transação.

## 7. Modelo base, histórico, exclusão e concorrência

### 7.1 Campos padrão (todas as entidades de negócio)

| Coluna | Tipo | Regra |
|--------|------|-------|
| `id` | `UUID PRIMARY KEY` | UUID v7 gerado no `SaveChanges` quando vem vazio (`Ids.New()`, monotônico no processo); um id informado precisa ser v7 (`400` se não for). Aceitar id já atribuído é o que permite restaurar com o mesmo id (§7.3) |
| `tenant_id` | `VARCHAR(14)` | Empresa da linha, preenchida pelo `SaveChanges` (§6) |
| `created_at` | `TIMESTAMPTZ` | `SaveChanges`, na criação |
| `created_by` | `UUID` | `SaveChanges`, do usuário do token |
| `updated_at` | `TIMESTAMPTZ` | `SaveChanges`, a cada gravação |
| `updated_by` | `UUID` | `SaveChanges` |

- **Sem coluna `version`:** não há concorrência otimista (§7.4).
- **Campos de auditoria fora do JSON:** `tenantId`, `createdAt`, `createdBy`, `updatedAt` e `updatedBy` têm `[Hidden]`. Eles não aparecem nas respostas e são ignorados no corpo das requisições; quem alterou o quê e quando é lido nas revisões (§7.2). O `PUT` preserva o `createdBy` de quem criou.
- **Validação:** o corpo do `POST` e do `PUT` passa pelo `Validator` de `Core/Validation.cs`, com atributos no estilo Bean Validation (`[NotBlank]`, `[Size(max: 255)]`, `[Pattern]`, `[DecimalMin]`, `[Valid]` para objetos e listas filhas); falha → `422 validation_error` com o campo em `errors` (`name`, `models[0].name`). Hoje: `name` obrigatório e até 255 caracteres em `Color`, `Brand`, `Model` e `Store`; `rgb` opcional no formato `#rgb`, `#rrggbb` ou `#rrggbbaa`; `cnpj` da loja opcional, guardado sem pontuação e checado pelo `StoreResource` (`CNPJ inválido.`).
- **Decimais como string** (`DecimalConverter`, `Core/Json.cs`): todo `decimal` sai como string decimal com a escala da coluna (`"12.5000"`, arquivo 01 §5); na entrada, string ou número.
- **Nomes em maiúsculas:** `Color`, `Brand`, `Model` (modelos da marca) e `Store` convertem `name` para maiúsculas no setter (`ToUpperInvariant()`). O nome é gravado e devolvido em maiúsculas (`"red"` → `"RED"`). Por isso:
  - a chave única do nome (`UNIQUE (tenant_id, name)`) não aceita a mesma palavra com outra caixa (`"Red"` e `"red"` dão `409`);
  - a ordenação por `name` é a da forma em maiúsculas;
  - os filtros já não diferenciam maiúsculas (§8.1), então `name=red` encontra `RED`;
  - os clientes mostram o nome como vem da API. Outros campos de texto (`rgb`, `cnpj` da loja) e as demais entidades (perfis, empresa, usuário) gravam o texto como recebido.

```csharp
public abstract class Model : IStamped, IAudited
{
    public Guid Id { get; set; }                       // UUID v7 gerado no SaveChanges se vier vazio
    [Hidden, NotAudited] public DateTimeOffset? CreatedAt { get; set; }
    [Hidden, NotAudited] public Guid? CreatedBy { get; set; }
    [Hidden, NotAudited] public DateTimeOffset? UpdatedAt { get; set; }
    [Hidden, NotAudited] public Guid? UpdatedBy { get; set; }
}

public abstract class TenantModel : Model, ITenantEntity     // entidade de empresa, com histórico
{
    [Hidden, NotAudited] public string TenantId { get; set; } = "";
}
// ChildModel: item de uma coleção (itens de um pedido), com tenant_id, cujo histórico vai junto com o pai
```

Não há colunas `deleted_at`/`deleted_by`: a exclusão é física e o histórico guarda o registro excluído (§7.3).

### 7.2 Histórico (`audit_revision` e `audit_record`)

Toda entidade de negócio que estende `TenantModel` é auditada (`IAudited`). Exceções: tabelas imutáveis, que já são o próprio histórico (`stock_movements`, `financial_transactions`, `service_order_status_history`), e derivadas (`stock_balances`, `document_sequence`). O histórico é gravado pelo próprio `SaveChanges` do `AppDb`, na mesma transação da alteração (no lugar do Envers da API Quarkus).

| Tabela | Colunas | Conteúdo |
|--------|---------|----------|
| `audit_revision` | `id bigint identity`, `tenant_id`, `timestamp` (epoch em ms), `user_id` | Uma revisão por transação, com o usuário do token (null em escritas sem usuário) |
| `audit_record` | `revision_id`, `tenant_id`, `entity_type`, `entity_id`, `rev_type` (`0` create, `1` update, `2` delete), `data` (JSON) | O registro inteiro depois da revisão, com as coleções filhas (no `delete`, como foi excluído) |

- O `data` é o JSON do registro sem os campos `[NotAudited]` (auditoria) e com os `[Hidden]` que não são de auditoria (caminhos de imagem). Campos sensíveis (`password_hash`, `token_hash`) nunca entram.
- Várias gravações do mesmo registro na mesma transação ficam num único `audit_record` (um create seguido de update continua create).
- Índice `(tenant_id, entity_type, rev_type)` para a lixeira; o histórico de um registro é lido por `(entity_type, entity_id)`, sempre com `tenant_id` da empresa.
- A revisão não guarda nome do usuário, request id nem IP.

**Histórico de um registro** — `GET /{r}/{id}/revisions` (permissão `{p}.audit`), **mais antigo primeiro**, sem paginação; `404` se o id nunca existiu na empresa; `[]` para um registro que existe sem histórico (os do seed do signup, gravados sem auditoria, §11):

```json
[
  {
    "revision": 2,
    "timestamp": "2026-10-24T15:09:34.338Z",
    "userId": "01a16e75-688f-7421-af17-4f4ce9dac433",
    "type": "create",
    "data": { "id": "01a16e75-c4f0-715f-bcf7-1097bf0c12ec", "name": "TEAL", "rgb": "#008080" }
  },
  {
    "revision": 3,
    "timestamp": "2026-10-24T15:09:34.410Z",
    "userId": "01a16e75-688f-7421-af17-4f4ce9dac433",
    "type": "update",
    "data": { "id": "01a16e75-c4f0-715f-bcf7-1097bf0c12ec", "name": "TEAL", "rgb": "#007070" }
  }
]
```

- `type` vem do `rev_type` (`0` → `create`, `1` → `update`, `2` → `delete`). Uma restauração aparece como `create` depois de um `delete`; quem exibe o histórico pode mostrá-la como "restaurado".
- `data` é o registro inteiro naquela revisão. A API não calcula os campos alterados: o cliente compara cada revisão com a anterior.
- `userId` é só o id; o nome vem de `GET /users` (membros da empresa), para quem tem `users.read`.
- Não há `?includeChildren` nem `GET /audit-logs`.
- **Dados migrados da API Quarkus:** as tabelas `_rev`/`rev` do Envers não são lidas. Um script de migração dos schemas por empresa para o banco compartilhado, com o histórico, está **pendente** (DECISIONS).

### 7.3 Exclusão, lixeira e restauração

- `DELETE /{r}/{id}` remove a linha (DELETE físico). O `SaveChanges` grava o `audit_record` de `delete` com **todos os dados**. Resposta `204`.

- **Regras de bloqueio** ficam no `BeforeDelete` de cada resource e respondem `409` em problem+json (`code` `cannot_delete`, com o motivo no `detail`). Hoje só os perfis têm regra (perfis de sistema não podem ser excluídos). Regras previstas para os módulos de negócio:
  - produto com saldo de estoque diferente de zero ou em pedido aberto;
  - categoria com subcategorias ou produtos;
  - parceiro com títulos financeiros em aberto;
  - documentos já concluídos (venda concluída, recebimento confirmado, título pago) — esses devem ser **cancelados/estornados**, não excluídos;
  - loja com depósitos; depósito com saldo.
- Uma exclusão barrada por FK do banco responde **`409` sem corpo** (`ProblemMiddleware`, §8.2).
- Filhos (ex.: `sales_order_items`) são excluídos junto com o pai (`OnDelete(Cascade)` e coleção do agregado), na mesma transação e, portanto, na **mesma revisão** (o `audit_record` do pai traz os filhos).
- **Lixeira:** `GET /{r}/trash` (permissão `{p}.trash`) lista os registros cuja última revisão é de exclusão (o `audit_record` mais recente de cada id tem `rev_type = 2`), da empresa (`tenant_id`), da exclusão mais recente para a mais antiga. Cada item tem o mesmo formato do histórico (§7.2): `revision`, `timestamp` (momento da exclusão), `userId` (quem excluiu), `type: "delete"` e `data` (o registro como foi excluído). Paginação como nas listas (`page`, `size`, `X-Total-Count`, `Link`).
- **Restaurar:** `POST /{r}/{id}/restore` (permissão `{p}.trash`) recria a entidade **com o mesmo id** a partir do `data` da revisão de exclusão, junto com os filhos excluídos na mesma revisão. O `SaveChanges` grava uma revisão de criação, que o histórico devolve como `create` (§7.2). Se o registro já existe (não foi excluído ou já foi restaurado) → **`409` sem corpo**. Se violar unicidade (ex.: outro produto com o mesmo SKU) ou uma referência obrigatória não existir mais → **`409` sem corpo** (violação de constraint, §8.2). Na restauração de um membro (`POST /users/{id}/restore`), as respostas de conflito saem em problem+json: o vínculo que não foi excluído (ou já foi restaurado) responde `409 conflict` ("O registro já existe."), e o usuário que já voltou à empresa por outro vínculo responde `409 restore_conflict`.
- O histórico e a lixeira são genéricos (o `AppDb` lê o `audit_record` pelo nome da entidade); o `Resource<T>` expõe `trash` e `restore` em todo cadastro.
- Arquivos no S3 de registros excluídos **são mantidos** até a limpeza (§9.5), para a restauração recuperar as imagens.
- **Exclusão definitiva das revisões** não é exposta na v1 (somente job de retenção configurável, desligado por padrão).

### 7.4 Concorrência

- **Não há concorrência otimista:** as entidades não têm token de concorrência (`[ConcurrencyCheck]`/`xmin`), as respostas não trazem `version` e o `PUT` não a recebe. Duas edições simultâneas do mesmo registro valem na ordem em que chegam: a última sobrescreve a anterior.
- O que mudou e quem mudou fica no histórico (§7.2).

### 7.5 Cache

- **Não há cache de segundo nível** de entidades (a API Quarkus cacheava `Company`, `Color`, `Brand` e `Store` lidos por id). Toda leitura vai ao banco; as consultas repetidas viram prepared statements (§3.2).
- O único cache é o `IMemoryCache` de cada instância: as permissões da membership (`Accesses`, 60 s, §5) e as consultas externas de CEP/CNPJ/municípios (`Lookups`). Com várias réplicas, uma mudança de perfil pode levar até 60 s para valer na outra instância.

## 8. Convenções de requisição e resposta

### 8.1 Endpoints CRUD (`Resource<T>`) e listagem

Cada cadastro é uma classe que estende o `Resource<T>` (`Core/Resource.cs`). Ela define só o prefixo das permissões; o caminho vai no mapa de rotas do `Program.cs`:

```csharp
public sealed class ColorResource : Resource<Color>
{
    protected override string Permission => "colors";      // permissões colors.read, colors.create, ...
}

// Program.cs
Resource<Color>.Map<ColorResource>(app, "/v1/colors");
```

Ganchos opcionais (métodos `protected virtual`): `Validate(entity, existing)` (regras antes de gravar, como conferir as referências na empresa, §6.1), `BeforeDelete(existing)` (bloqueios, §7.3), `AfterWrite()` e `AfterCreate(entity)` (depois do commit), `TrashPermission` (para módulos sem `.trash` no catálogo: os perfis usam `roles.delete` na lixeira e na restauração, e os membros, que não usam o `Resource<T>`, usam `users.delete`), `SearchFields` (campos de texto do `q`), `ExtraParams`/`Extra(query)` (filtros próprios, como o `categoryId` com subcategorias de `/products`), `Present(entity)` (esconde campos na resposta, como o custo do produto) e `Routes(group)` (rotas a mais no grupo). Os documentos com fluxo estendem `DocumentResource<T>`, que acrescenta o status editável (`EditableStatuses`), `KeepReadOnly` e `ValidateDocument`.

| Rota | Permissão | Comportamento |
|------|-----------|---------------|
| `GET /{r}?page=0&size=20&sort=name,-rgb&name:contains=azu` | `{p}.read` | Array JSON. `page` começa em **0**; `size` padrão 20, sem máximo; `sort` com campos separados por vírgula (prefixo `-` = desc). Filtros `campo=valor` ou `campo:operador=valor` (abaixo). Total em `X-Total-Count`; páginas em `Link` (`first`, `last`, `previous`, `next`) |
| `GET /{r}/count` | `{p}.read` | Total de registros, **sem** filtros |
| `GET /{r}/{id}` | `{p}.read` | Objeto JSON; `404` se não existir na empresa |
| `POST /{r}` | `{p}.create` | `201` + `Location` + objeto criado |
| `PUT /{r}/{id}` | `{p}.update` (ou `{p}.create` se o id não existir) | Substitui o registro inteiro com o id do path, mantendo o `createdBy` de quem criou. Registro existente → `204` sem corpo; id inexistente → cria com esse id, `201` + `Location` + objeto |
| `DELETE /{r}/{id}` | `{p}.delete` | `204`; `404` se não existir; bloqueios (§7.3) |
| `GET /{r}/trash`, `POST /{r}/{id}/restore`, `GET /{r}/{id}/revisions` | `{p}.trash`, `{p}.trash`, `{p}.audit` | §7.2 e §7.3 |

**Filtros** (em campos de texto, sem diferenciar maiúsculas):

| Operador | Exemplo | Significado |
|----------|---------|-------------|
| `eq` (padrão) | `name=RED` ou `name:eq=red` | igual |
| `ne` | `name:ne=red` | diferente (inclui nulos) |
| `contains`, `ncontains` | `name:contains=re` | contém / não contém |
| `startswith`, `endswith` | `name:startswith=r` | começa / termina com |
| `in` | `name:in=red&name:in=blue` | um dos valores (o parâmetro se repete por valor) |
| `null`, `nnull` | `name:null=` | vazio ou nulo / preenchido (o valor é ignorado) |

Campos booleanos, UUID, numéricos e de data (`DateOnly`, `DateTimeOffset`) aceitam `eq`, `ne`, `in`, `null` e `nnull`; numéricos e datas também `gt`, `gte`, `lt` e `lte` (`salePrice:gte=10`, `isSupplier=true`, `parentId=0192...`). Um valor que não converte para o tipo do campo → `400`.

**Busca `q`:** nos resources que definem `searchFields()`, `?q=texto` procura o texto (contém, sem diferenciar maiúsculas) em qualquer desses campos, combinado com os demais filtros. Ainda sem `unaccent` nem índice trigram (03 §1, **previsto**): hoje a busca diferencia acentos.

- **Não há `/search`, `ids` nem `/export`:** as telas de listagem usam o próprio `GET /{r}` com filtros, `q` e `X-Total-Count`.
- **Não há `PATCH`** e não há envelope: item é o objeto, lista é o array.
- Campo de `sort` ou de filtro inexistente (ou, no filtro, uma coleção/array) e operador inválido → `400`.
- O JSON da entidade é o contrato (System.Text.Json, camelCase): campos de auditoria são `[Hidden]` (§7.1); referências são ids (`categoryId`); campos mantidos pela API são somente leitura (`[ReadOnlyApi]`: `averageCost`, `currentBalance`, `isSystem`), e caminhos de imagem são `[Hidden]`, expostos como `imageUrl`/`imageThumbUrl`. Campos condicionados a permissão (`costPrice`, `averageCost`) voltam `null` para quem não tem `products.view_cost` (gancho `present`), e no `PUT` dessa pessoa o custo gravado é mantido.
- As escritas rodam numa transação própria (`InTransaction`); uma violação de constraint no `SaveChangesAsync` responde `409` (§8.2).
- Filhos editados junto com o pai (ex.: `addresses[]` do parceiro) são coleções de `ChildModel` do agregado, mescladas pelo `Merger` (o que não vem no JSON é removido), e vêm no mesmo JSON.
- **Documentos com fluxo** (vendas, compras, OS, títulos, transferências, inventários) usam o `DocumentResource<T>` ou endpoints próprios com as **mesmas convenções**: `GET /{r}` (com filtros, `page`/`size`/`sort` e `X-Total-Count`), `GET /{r}/{id}`, `POST`, `PUT`, `DELETE`, `trash`, `restore`, `revisions` e as ações `POST /{r}/{id}/{acao}`.

### 8.2 Erros (`application/problem+json`, RFC 9457)

O `ProblemMiddleware` (`Core/Http.cs`) e o `UseStatusCodePages` convertem as falhas previstas em:

```json
{
  "type": "https://decisao.net/errors/validation_error",
  "title": "Dados inválidos",
  "status": 422,
  "code": "validation_error",
  "detail": "Um ou mais campos são inválidos.",
  "errors": { "document": ["CNPJ inválido"], "items[0].quantity": ["Deve ser maior que zero"] },
  "requestId": "6a1f..."
}
```

| HTTP | `code` | Quando |
|------|--------|--------|
| 400 | `bad_request` | JSON malformado ou com tipo errado, id que não é UUID v7, parâmetro inválido no caminho (`/colors/abc`), filtro, ordenação ou paginação inválidos (`detail` diz qual) |
| 401 | `unauthorized`, `token_expired`, `token_invalid`, `invalid_credentials`, `account_locked` | Auth |
| 403 | `forbidden`, `membership_inactive` | Sem permissão (`detail` informa a permissão) |
| 404 | `not_found` | Inexistente no tenant (nunca revelar que existe em outro tenant) ou rota inexistente |
| 405 | `method_not_allowed` | Método não aceito na rota |
| 406 | `not_acceptable` | `Accept` que a rota não produz |
| 409 | `conflict`, `duplicate`, `cannot_delete`, `restore_conflict`, `last_owner`, `company_already_registered`, `email_already_registered` (e, nos módulos de negócio, `invalid_status_transition`, `insufficient_stock`, `cash_session_closed`) | Regras verificadas no código. **Violação de constraint do banco e restauração de registro que já existe respondem `409` sem corpo** (abaixo) |
| 413 | `payload_too_large` | Upload |
| 415 | `unsupported_media_type` | Tipo de arquivo, ou `Content-Type` que a rota não aceita |
| 422 | `validation_error`, `invalid_reference`, `report_too_large` | Validação |
| 500 | `internal_error` | Sem detalhes internos; logado com o request id |
| 503 | `service_unavailable` | Pool de conexões esgotado por mais de `DATABASE_ACQUISITION_TIMEOUT` (`Retry-After: 1`) |

Mapeamentos (`ProblemMiddleware`):
- Todo problem+json leva `requestId`, o mesmo valor do header `X-Request-Id` (§3).
- `Problem(status, code, title, detail, errors)` → problem+json como declarado.
- Validação (`Validator`, §7.1) → `422 validation_error` (caminho da propriedade em `errors`).
- Falha de autenticação → `401` (`unauthorized`, `token_expired`, `token_invalid`); falta de permissão → `403 forbidden`.
- `PostgresException` de constraint (SQLSTATE `23…`: unicidade `23505`, FK `23503`, check `23514`) → **`409` sem corpo**. O cliente não recebe o campo em conflito.
- `POST /{r}/{id}/restore` de um registro que já existe → **`409` sem corpo** (`ConflictWithoutBody`).
- `JsonException` (JSON malformado, tipo errado) → `400 bad_request`, com o campo e o motivo no `detail`.
- `BadHttpRequestException` → `400 bad_request`, ou `413 payload_too_large` quando o corpo passa do limite do Kestrel.
- Respostas sem corpo de rota inexistente, método não aceito ou tipo não aceito (404, 405, 415) → problem+json pelo `UseStatusCodePages`. Um id do caminho que não é UUID responde `400 bad_request`.
- Tempo esgotado na espera por conexão do pool (`DATABASE_ACQUISITION_TIMEOUT`) → `503 service_unavailable` com `Retry-After: 1`.
- Qualquer outra exceção → `500 internal_error`, logada com o request id; antes, a cadeia de causas é examinada, para que uma das falhas acima embrulhada (por exemplo, numa `DbUpdateException`) receba o tratamento dela.

### 8.3 Rate limit (na CDN)

O rate limit **não é feito pela API**: fica nas regras de rate limiting da CDN que fica na frente do servidor. A API não tem Bucket4j, filtro de limite, variáveis `RATE_LIMIT_*` nem headers `RateLimit-*`, e não responde `429`.

- **Por quê:** a CDN barra o excesso antes de ele chegar às instâncias, conta as requisições de todas as réplicas juntas (a API guardaria os contadores em memória, por instância) e já conhece o IP real do cliente.
- **O que a API mantém:** o bloqueio progressivo de conta (§5.2), que fica no banco, vale entre réplicas e não depende do IP.
- **Regras recomendadas na CDN** (por IP do cliente; ajustar conforme o uso real):

| Regra | Rotas | Limite |
|-------|-------|--------|
| auth | `POST /v1/auth/signin`, `/signup`, `/recover-password`, `/reset-password`, `/invitations/*/accept`, `GET /v1/auth/invitations/*` | 10/min |
| refresh | `POST /v1/auth/refresh` | 30/min |
| upload | rotas multipart (`/image`, `/images`, `/attachments`, `/avatar`, `/logo`, `/signature`) | 30/min |
| heavy | `/v1/reports/*`, `*/export`, `/v1/products/import` | 10/min |
| global | `/v1/*` | 1.200/min |

- O limite global é alto de propósito: no Brasil, muitos usuários móveis saem pelo mesmo IP (CGNAT das operadoras) e todos os caixas de uma loja costumam compartilhar um IP.
- Ficam fora das regras: `/q/health/*` (usado pelos healthchecks do Docker, que não passam pela CDN) e `OPTIONS`.
- Um `429` é respondido pela CDN, com `Retry-After`, e não segue o formato problem+json da API (§8.2).

**Clientes:** o cliente da API de cada front trata o `429`: não refaz automaticamente `POST/PUT/DELETE`; em `GET`, refaz uma única vez depois de `Retry-After` se for menor que 5 s. Web, admin e mobile mostram a mensagem "Muitas tentativas. Aguarde N segundos." (nas telas de login, com contagem regressiva no botão).

## 9. Armazenamento de arquivos (S3 compatível)

### 9.1 Abstração

```csharp
public interface IStorage
{
    Task Put(string key, byte[] bytes, string contentType, string cacheControl);
    Task Delete(string key);
    string PresignedGet(string key, TimeSpan ttl, string? downloadName = null);
    string? PublicUrl(string key);          // presente se S3_PUBLIC_BASE_URL definido
    Task<byte[]?> Read(string key);         // logo da empresa nos relatórios
}
```

- `S3Storage` usa o `AmazonS3Client` do `AWSSDK.S3` 4, com `ServiceURL = S3_ENDPOINT`, região, credenciais estáticas e `ForcePathStyle = S3_FORCE_PATH_STYLE`; as URLs assinadas saem do `GetPreSignedURL`. Funciona com RustFS, MinIO, Cloudflare R2 e AWS S3 sem mudança de código.
- `MemoryStorage` para testes (`STORAGE_BACKEND=memory`).

### 9.2 Chaves (caminhos)

O banco guarda **somente a chave** (ex.: `image_path`), nunca a URL completa. `{company_id}` é o id da empresa (o CNPJ).

```
{company_id}/{entidade}/{id_do_registro}/{uuid_v7}.{ext}
{company_id}/{entidade}/{id_do_registro}/{uuid_v7}_thumb.jpg

ex.: 12ABC34501DE35/products/0192f5e0-.../0192f6aa-....jpg
     12ABC34501DE35/service-orders/0192f7.../attachments/0192f7bb-....pdf
     12ABC34501DE35/company/logo/0192f7cc-....png
```

### 9.3 Imagens (produto, galeria, categoria, loja, logo da empresa, avatar)

- Upload: `PUT /products/{id}/image` (multipart, campo `file`, `IFormFile`). Também: `/product-categories/{id}/image`, `/stores/{id}/image`, `/companies/current/logo`, `/auth/me/avatar`, `POST /products/{id}/images` (galeria).
- Aceitos (pelo conteúdo, magic bytes): JPEG, PNG, WebP. Máx. 10 MB. Dimensão máx. de entrada 8000×8000.
- Processamento (`ImageProcessor`, SkiaSharp, na própria requisição, limitado por `IMAGE_MAX_CONCURRENT`, §3.2): corrige orientação EXIF, descarta metadados, redimensiona para no máximo **1600 px** no maior lado e gera **thumbnail 320 px**. Saída em **JPEG** (qualidade 82); imagens com transparência saem em **PNG**. A saída é a mesma da API Quarkus, então as imagens já gravadas continuam válidas.
- Fluxo transacional (`Images`): 1) faz upload dos objetos novos; 2) atualiza `image_path` na transação; 3) após o commit, apaga os objetos antigos (em caso de falha no passo 2, apaga os novos).
- `DELETE /products/{id}/image` remove a imagem (zera o caminho e apaga o objeto após commit).
- Respostas trazem: `imagePath`, `imageUrl`, `imageThumbUrl` (URL pública se `S3_PUBLIC_BASE_URL` existir, senão presigned GET com TTL de 1 h). `Cache-Control: public, max-age=31536000, immutable` nos objetos (chaves são únicas).

### 9.4 Documentos e anexos

- Tabela genérica `attachments` (`entity_type`, `entity_id`) para PDFs, fotos de OS, comprovantes, XML de NF-e de compra.
- `POST /{recurso}/{id}/attachments` (multipart: `file`, `description?`, `kind?`), `GET /{recurso}/{id}/attachments`, `DELETE /attachments/{id}`, `GET /attachments/{id}/download` → `302` para URL assinada com `Content-Disposition: attachment; filename="<nome original>"`.
- Tipos aceitos: imagens, PDF, XML, TXT, CSV, DOCX, XLSX. Máx. 10 MB.
- Recursos com anexos: `partners`, `products`, `purchase-orders`, `purchase-receipts`, `sales-orders`, `service-orders`, `financial-titles`.

### 9.5 Limpeza

Job diário compara objetos do bucket com caminhos referenciados no banco (por prefixo de tenant), **incluindo os snapshots de registros na lixeira** (revisões `DEL` sem restauração), e remove órfãos com mais de 24 h.

## 10. Numeração de documentos

- Tabela `document_sequence (tenant_id, key, prefix, next_value, padding)`, chave `(tenant_id, key)` (`AppDb.NextNumber(key)`). Chaves: `sales_order`, `sales_quote`, `purchase_order`, `purchase_receipt`, `service_order`, `financial_title`, `stock_transfer`, `inventory_count`.
- Obtém o número dentro da mesma transação com um único `update document_sequence set next_value = next_value + 1 where tenant_id = … and key = … returning …`: o lock de linha do `UPDATE` evita duplicidade, e cada empresa tem a própria sequência (a primeira venda de toda empresa é `PV-000001`).
- Formato exibido: `prefix + zero-padding` (ex.: `OS-000123`). Coluna `number` guarda o inteiro; `code` guarda o formatado.
- Configurável por tenant em Configurações (prefixo e próximo número, nunca menor que o último usado).

## 11. Seed do tenant (no signup)

O `Seeder` (`Auth/Seeder.cs`) grava, na transação do signup e com o `tenant_id` da empresa nova, os itens abaixo (os de sistema com `is_system = true`, que não podem ser excluídos). Na API Quarkus, o mesmo seed vinha das migrations Flyway de cada schema. Os itens marcados **(previsto)** dependem de tabelas ainda não criadas:

- Roles de sistema: `owner`, `admin`, `manager`, `seller`, `technician`, `stock_keeper`, `finance` com as permissões padrão (arquivo 04).
- Loja `MATRIZ` com o CNPJ da empresa (quando o id tem 14 caracteres) e depósito `Principal` (`D01`, `is_default = true`). `is_headquarters` e os demais dados da loja seguem previstos.
- Unidades: `UN` (Unidade), `KG` (Quilograma, 3 casas), `G`, `L` (Litro, 3 casas), `ML`, `M` (Metro, 2 casas), `M2`, `CX` (Caixa), `PC` (Peça), `PAR`, `HR` (Hora — serviços).
- Contas financeiras `Caixa da loja` (tipo `cash`), `Conta bancária` (`checking`) e `Cartões a receber` (`card_receivables`), onde caem PIX e transferência, e os cartões de débito e crédito.
- Formas de pagamento: Dinheiro (com troco, na conta `Caixa da loja`), PIX, Cartão de débito (D+1), Cartão de crédito (D+30, até 12x), Boleto, Transferência, Crediário (prazo, até 12x); boleto e crediário geram conta a receber. Taxas zeradas: a empresa ajusta.
- Condições de pagamento: À vista; 30 dias; 30/60; 30/60/90.
- Plano de contas padrão, com as raízes `1 Receitas` e `2 Despesas` (receitas: 1.01 Vendas de mercadorias, 1.02 Prestação de serviços, 1.03 Outras receitas; despesas: 2.01 Compras de mercadorias, 2.02 Fornecedores, Salários, Pró-labore, Aluguel, Energia, Água, Internet/Telefone, Impostos (DAS), Tarifas bancárias, Taxas de cartão, Marketing, Manutenção, 2.14 Outras despesas), com o grupo da DRE de cada uma.
- Sequências de documentos com `next_value = 1` e prefixos: `PV-` (pedido de venda), `ORC-`, `PC-`, `REC-`, `OS-`, `TIT-`, `TRF-`, `INV-`.
- **(previsto)** Configurações (`companies.settings`): `{ "allowNegativeStock": false, "requireCashSession": true, "maxDiscountPercentWithoutApproval": "10", "defaultWarrantyDays": 90, "quoteValidityDays": 15 }`.

## 12. Tarefas em segundo plano

Um `BackgroundService` (`Jobs`, `Core/Hosting.cs`) roda um laço assíncrono por tarefa (`Every(período, trabalho)`). Uma falha vai para o log e não para o laço. Com várias réplicas, todas rodam os laços; cada execução pega `pg_try_advisory_xact_lock(<id do job>)` e sai se não conseguir (`MailWorker.SendLock` = 1001, `MailWorker.CleanupLock` = 1002, `QuoteExpiry.Lock` = 1101). Jobs por empresa filtram `tenant_id` no SQL. `JOBS_ENABLED=false` desliga todos (testes, que chamam os jobs direto).

| Job | Frequência | Ação |
|-----|-----------|------|
| `send_mail` | 10 s | envia o `email_outbox` pendente, 20 por vez; uma falha é tentada de novo depois de 1, 2, 3 e 4 min, e na 5ª vira `failed` |
| `expire_tokens` (`MailWorker.Cleanup`) | 1 h | apaga refresh/reset/convites expirados há mais de 7 dias |
| `mark_overdue_installments` | — | **não existe:** a parcela vencida não muda de status; `overdue` é calculado na leitura (`overdue: true`, filtro `overdue=true`) |
| `expire_quotes` (`QuoteExpiry`) | 1 h | orçamentos com `valid_until` antes de hoje → `expired`, empresa por empresa (`tenant_id = $1`), por `UPDATE` direto (sem revisão) |
| `orphan_files` | diário | **previsto** (§9.5) |

E-mails são gravados em `email_outbox` na transação de negócio e enviados pelo worker com o MailKit (`SmtpMailer`; com `MAIL_MOCK=true`, o `MockMailer` só registra), o que garante o envio mesmo se o SMTP falhar no momento.

## 13. Observabilidade

- **Health**, nos mesmos caminhos da API Quarkus (os healthchecks e monitores não mudam): `GET /q/health`, `GET /q/health/live` e `GET /q/health/ready`, com o mesmo JSON (`status`, `checks`).
  - O live responde `UP` sem consultar nada; o ready e o `/q/health` fazem `select 1` no banco e respondem `503` com `DOWN` se falhar. **Não** há check do storage.
  - O `HEALTHCHECK` da imagem usa `/q/health/live`.
- **Logs:** o logger padrão do ASP.NET Core, em texto no console. Não há log JSON nem escopo com `requestId`, `tenantId` e `userId` (previsto: `AddJsonConsole` e um escopo no `ProblemMiddleware`). Os erros 500 são logados com o request id.
- **Métricas:** não há `/metrics`. Previsto, exposto só na rede interna (OpenTelemetry com exportador Prometheus; o ASP.NET Core, o Kestrel e o Npgsql já publicam métricas em `System.Diagnostics.Metrics`).

## 14. Testes da API

Implementado (`dotnet test` em `api/`, 114 testes, arquivo 09):
- **Integração** (xUnit + `WebApplicationFactory<Program>`, um PostgreSQL 18 próprio, `MemoryStorage`, mailer mock, jobs desligados): auth, membros, convites e perfis, CRUD dos cadastros (filtros, ordenação, paginação, lixeira, restauração, revisões, validação, compressão), estoque (custo médio e concorrência no saldo), compras, vendas, financeiro, OS, relatórios em JSON/CSV/PDF e dashboard, problem+json e request id, decimais como string, utils e os jobs (`MailWorkerTest`, inclusive o advisory lock). Signup com CNPJ numérico e alfanumérico.
- **Isolamento** (`Tenancy/TenantIsolationTest`): nenhuma tabela sob política de RLS; uma empresa não lê, não altera e não exclui o registro de outra (o `PUT` com o id de outra empresa responde `409`); o seed de cada empresa é próprio; a numeração de documentos é por empresa; todo relatório do catálogo emitido por uma empresa deixa de fora as linhas da outra.
- **Banco dos testes:** o `ApiFactory` sobe o PostgreSQL dos binários do embedded-postgres (`EMBEDDED_POSTGRES_TXZ`) ou usa o servidor de `TEST_DATABASE_ADMIN_URL`, cria uma role **sem superusuário** para a API (como em produção) e aplica as migrations.
- Não há testes contra a imagem publicada (a API Quarkus rodava as classes `*IT` contra o binário nativo), teste de arquitetura nem cobertura mínima.

Previsto:
- **Unitários:** validadores (CPF/CEP), cálculo de custo médio, totais de documentos, máquinas de estado, política de senha.
- **Ponta a ponta:** a jornada completa do arquivo 09 §4 numa classe só, com os valores esperados de lá.
- **Arquitetura:** um teste que recuse `.Result`/`.Wait()` e SQL sem `tenant_id` (§3.2, §6).
- **Cobertura mínima** de 80% nos services e em `Core/` (o `coverlet.collector` já está no projeto de testes: `dotnet test --collect "XPlat Code Coverage"`).

## 15. OpenAPI e Scalar UI

A API publica um contrato **OpenAPI** gerado do código pelo `Microsoft.AspNetCore.OpenApi` e a **Scalar UI** (`Scalar.AspNetCore`), em dev e em produção, para explorar e testar os endpoints. **Não há Swagger UI.**

### 15.1 Geração

- O contrato é **gerado a partir das rotas** (`builder.Services.AddOpenApi()`), nunca escrito à mão. Cada grupo de rotas tem uma tag (`WithTags`): `Auth`, `Reports`, `Utils`..., e o `Resource<T>` usa o nome da entidade (`Color`, `Product`). Ainda não há `WithSummary`/`WithDescription` nas rotas.
- Não há transformers de documento, `x-permission`, respostas de erro reutilizáveis, exemplos nem `servers`: sem `servers`, a Scalar chama a API na mesma origem em que foi aberta. As permissões exigidas aparecem só no arquivo 04.
- Como os handlers devolvem `IResult`, os corpos de resposta nem sempre têm esquema no contrato; o formato de referência é o do arquivo 04.

### 15.2 Endpoints de documentação

| Rota | Conteúdo |
|------|----------|
| `GET /openapi/v1.json` | contrato em JSON |
| `GET /docs` | **Scalar UI** (`MapScalarApiReference`, título "API Reference"), que lê `/openapi/v1.json`; a biblioteca vem empacotada no pacote NuGet, com versão fixa |

- As rotas são públicas (sem token) e existem em dev e produção.
- Os caminhos mudaram em relação à API Quarkus (`/q/openapi`, `/docs/`, `/q/swagger-ui`).
- **Testar:** chamar `POST /v1/auth/signin` (ou `/v1/auth/signup`), copiar o `accessToken` e informá-lo como token Bearer em **Authentication** na Scalar.

### 15.3 Contrato fora da API

- O contrato não é exportado no build nem versionado no repositório (**previsto**: gerar `openapi.json` no build com `Microsoft.Extensions.ApiDescription.Server`, para o `npm run gen:api` dos clientes), e o CI não confere mudanças incompatíveis.
- Não há testes de contrato nem validação das respostas contra o contrato.
- Os clientes não geram tipos a partir do contrato: o admin declara os tipos à mão (`admin/src/session.ts`, `admin/src/models.ts`).

## 16. Publicação e imagem

A API é publicada como aplicação **framework-dependent** sobre a imagem oficial do ASP.NET Core. Não há build nativo (Native AOT): o suporte do EF Core a AOT ainda é experimental, o QuestPDF e a serialização por reflexão também o dificultam, e a imagem JIT já atende às metas abaixo.

- Build: `api/Dockerfile`, em dois estágios: `dotnet publish -c Release -r linux-<x64|arm64>` no `sdk:10.0` (a arquitetura da plataforma da imagem, `TARGETARCH`; o CI publica `linux/arm64`, a arquitetura do servidor e do runner) e execução no `aspnet:10.0`, com `libfontconfig1` (fontes do QuestPDF) e `curl` (healthcheck). O `tzdata` e o ICU vêm da imagem: `America/Sao_Paulo` e a formatação pt-BR funcionam sem configuração (`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false`).
- Execução como o usuário `app` (não root), porta `8080` (`ASPNETCORE_URLS=http://+:8080`), `HEALTHCHECK` em `/q/health/live`.
- As chaves do JWT e as senhas entram por secrets e variáveis (§4), nunca na imagem.
- **Produção** (`api/docker-compose.prod.yml`, arquivo 01 §6): uma instância da API com `mem_limit: 512m` e o PostgreSQL 18, sem balanceador; S3 externo. Com o limite, o GC do .NET usa o limite do cgroup como teto do heap; não é preciso ajustar `DOTNET_GCHeapHardLimit`.
- **CI** (`.github/workflows/api.yml`): `dotnet format --verify-no-changes`, `dotnet build -warnaserror`, `dotnet test` e o build da imagem, publicada no Docker Hub (`production:latest`) só a partir da `main` (arquivo 01 §5); qualquer falha impede a imagem.
- **Medido no benchmark** (2026-10-25, mesmo banco, 50 conexões, limite de 512 MB): inicialização em cerca de 3 s; 190 MB de RSS em repouso; entre 1,3 e 2 vezes a vazão da API Quarkus nas leituras, com cerca de metade do p99; o pico ficou no limite de 512 MB sem ser morto pelo OOM killer (a JVM do Quarkus foi morta no mesmo cenário). Os números estão no DECISIONS.
- Metas: inicialização < 5 s; RSS em repouso < 256 MB; jornada completa e carga do benchmark dentro de 512 MB.

## 17. Relatórios em PDF (QuestPDF)

Os relatórios do arquivo 04 §12.2 são emitidos pela API em JSON, CSV ou **PDF**. O PDF é gerado com **QuestPDF** (licença Community) e baixado diretamente da API; os clientes não montam esses PDFs. O layout é o mesmo dos templates JasperReports da API Quarkus: mesmas colunas, formatos, cabeçalho, subtotais, totais, notas, mensagem de vazio e rodapé.

### 17.1 Fluxo

```
GET /reports/abc-curve?dateFrom=2026-07-01&dateTo=2026-09-30&criterion=revenue&format=pdf
  → ReportEndpoints valida parâmetros e permissão
  → AbcCurveReport.Query(context)        # SQL com tenant_id = @tenant → linhas (dicionários) + totais
  → format=json → JSON | format=csv → CSV | format=pdf → ReportRenderer.Pdf(report, rows, header)
```

- Cada relatório é uma classe de `Reports/Catalog.cs` derivada de `Report` com: `id`, título, descrição, nome do arquivo, permissão, orientação, parâmetros e colunas (que alimentam o catálogo `GET /reports`) e a consulta. O catálogo segue a ordem do arquivo 04 §12.2.
- **Colunas:** cada uma tem chave, rótulo (CSV, telas e PDF), tipo (`text`, `money`, `quantity`, `percent`, `integer`, `date`, `datetime`) e se é somada (subtotal por grupo e total). Sem `products.view_cost`, as colunas de custo e margem saem do JSON, do CSV e do PDF. Relatórios agrupados trazem a chave `group` em cada linha.
- **A consulta é a mesma para os três formatos**: o PDF mostra exatamente as linhas e os totais do JSON.
- **Isolamento:** as consultas são SQL escrito à mão pelo `Sql.Rows`, que **recusa** uma consulta sem `@tenant` e sempre passa a empresa do token nesse parâmetro (§6). O renderizador só recebe as linhas prontas; não acessa o banco.
- Valores calculados (totais, % da curva ABC, classes) são calculados em C# e passados prontos; o renderizador só formata e soma por grupo.

### 17.2 Layout

- Um único renderizador (`ReportRenderer`, `Reports/Report.cs`) monta todos os relatórios a partir das colunas: não há um template por relatório. Mudar o layout é mudar código C#, coberto pelos testes.
- Esqueleto: cabeçalho da página (logo, nome fantasia, CNPJ formatado, título, filtros aplicados), cabeçalho das colunas repetido em cada página, linhas zebradas, grupo com subtotal (quando agrupado), total geral, mensagem de vazio, notas (linhas que o relatório calcula, como o resumo por classe da curva ABC) e rodapé ("Emitido em … por …" e "Página X de Y").
- **Dados do cabeçalho:** nome e CNPJ da empresa, logo (bytes lidos do storage; ausente → só o nome), título, filtros em texto (ex.: "Período: 01/07/2026 a 30/09/2026 · Critério: faturamento"), momento da emissão no fuso `America/Sao_Paulo` (`Clock.Zone`; `companies.timezone` não existe ainda) e o usuário.
- **Formatação pt-BR:** moeda `R$ #.##0,00`, quantidade com as casas da unidade, datas `dd/MM/yyyy`, documentos com máscara, booleanos "Sim"/"Não". Números alinhados à direita.
- Orientação por relatório (retrato ou paisagem, coluna "PDF" da tabela do arquivo 04 §12.2), papel A4, margens de 24 pt, fonte 8 pt no corpo.
- **Fontes:** a fonte padrão do QuestPDF, embutida no PDF (subconjunto), com `libfontconfig1` na imagem; acentuação correta em qualquer leitor.
- PDF/A não é exigido na v1.

### 17.3 Resposta

| Item | Valor |
|------|-------|
| Status | `200` |
| `Content-Type` | `application/pdf` |
| `Content-Disposition` | `attachment; filename="curva-abc-2026-07-01-a-2026-09-30.pdf"` (nome pt-BR do relatório + período ou data de emissão, sem acentos) |
| `Cache-Control` | `no-store` (dados do tenant) |
| Compressão HTTP | não (o PDF já é comprimido) |

- Sem linhas → PDF com cabeçalho, filtros e a mensagem "Nenhum registro encontrado para os filtros informados." (não é erro).
- Acima de `REPORT_MAX_ROWS` linhas → `422 report_too_large` antes de renderizar.
- Geração na própria requisição, com no máximo `REPORT_MAX_CONCURRENT` renderizações simultâneas por instância (`SemaphoreSlim`); a espera que passa de `REPORT_TIMEOUT_SECONDS` responde `503 service_unavailable` com `Retry-After: 1`. As rotas `/reports/*` entram na regra `heavy` do rate limit da CDN (§8.3).
- **Previstas** com a observabilidade (§13): as métricas `report_generation_seconds{report,format}` e `report_rows{report}`.

### 17.4 Testes

- `ReportTest`: todos os relatórios do catálogo em JSON, CSV e PDF com dados reais (`%PDF` no início), o texto do PDF (extraído com PdfPig) dos relatórios principais com os valores formatados em pt-BR, visibilidade do vendedor, limite do período e dashboard.
- `TenantIsolationTest`: todo relatório emitido pela empresa B deixa de fora os dados da empresa A, e os relatórios de documento (`cash-session`, `inventory-count-sheet`) com o id de A respondem `404`.

# 02 — API (Go, echo e huma)

A API fica em `api/` (Go, echo v5 com huma v2, pgx/v5 com `pgxpool`, sqlc, shopspring/decimal, go-playground/validator, PostgreSQL 18), desde 2026-11-01. **Cada empresa tem o seu schema PostgreSQL**, e uma empresa sem uso por 90 dias é avisada e excluída (§18). As APIs anteriores (Quarkus, ASP.NET Core, Rust) estão em [DEPRECATED.md](DEPRECATED.md).

## 1. Dependências (`api/go.mod`)

Um módulo só, `decisao`, com o binário em `cmd/decisao` (lê as settings, aplica as migrations, sobe os jobs e o servidor, e o comando `seed-demo`). Toda chamada ao banco, ao storage, ao SMTP e aos serviços externos recebe o `context` da requisição, que a cancela quando o cliente desiste.

| Módulo | Uso |
|--------|-----|
| `github.com/labstack/echo/v5` | Roteamento, middlewares (CORS, gzip, limite do corpo, recuperação de panic → `500`) |
| `github.com/danielgtaylor/huma/v2` (com `adapters/humaecho`) | Operações tipadas sobre o echo: leitura e validação de parâmetros e corpo, erros RFC 9457 e o OpenAPI gerado (§8.2, §15) |
| `github.com/jackc/pgx/v5` (`pgxpool`), `pgx-shopspring-decimal`, `pgx-google-uuid` | Pool, SQL escrito à mão, `numeric` como `decimal.Decimal` e `uuid` como `uuid.UUID` |
| sqlc (gerador, `sqlc.yaml`) | Código Go das consultas fixas de `db/queries/` (`internal/dbq/`) |
| `github.com/shopspring/decimal` | Dinheiro, quantidades e percentuais |
| `github.com/go-playground/validator/v10` | Regras dos campos (§7.1) |
| `github.com/google/uuid` | Ids v7 |
| `github.com/golang-jwt/jwt/v5` | Emissão e validação do access token JWT RS256 (§5); as assinaturas válidas ficam em cache até a expiração do token |
| `golang.org/x/crypto` (`argon2`, `bcrypt`) | Argon2id das senhas (§5.2); bcrypt só para verificar hashes `$2…` antigos |
| `github.com/minio/minio-go/v7` | Storage S3 compatível (§9) |
| `github.com/disintegration/imaging`, `golang.org/x/image` | Leitura, orientação EXIF, redimensionamento (§9.3) |
| `golang.org/x/sync` (`singleflight`) | Uma consulta só por chave quando várias requisições pedem o mesmo dado ao mesmo tempo |
| Teste: `github.com/fergusstrange/embedded-postgres` | PostgreSQL 18 embarcado dos testes Go (arquivo 09) |

O JSON é escrito pela própria API (`internal/core/json.go` e `jsonfast.go`): objetos na ordem das chaves, decimais como string com a escala da coluna e o mesmo escape do `encoding/json` sem escapar HTML. Não há ORM nem motor de templates: o CRUD é genérico pela descrição dos campos (`Spec`, §8.1) e o PDF é gerado por `internal/reports/pdf.go` (§17).

## 2. Estrutura do projeto

Um pacote por assunto em `internal/`; a infraestrutura compartilhada fica em `internal/core/`. Cada módulo expõe `Routes(app, e)`, e `internal/server/server.go` junta todos, com o prefixo da versão no caminho (`/v1/...`, §3.1).

```
api/
├── go.mod, go.sum
├── mise.toml                      # versão do Go (a mesma do CI e do Dockerfile)
├── sqlc.yaml                      # gerador das consultas fixas
├── Dockerfile                     # imagem de produção (§16)
├── atlas.hcl                      # Atlas: o diretório das migrations e o banco de dev (§18.1)
├── docker-compose.yml             # dev: PostgreSQL 18, RustFS, migrate, a API e o pgAdmin
├── docker-compose.prod.yml        # produção: PostgreSQL 18, migrate e a API, S3 externo (01 §6)
├── docker/                        # init.sql (dev), init-prod.sh (produção): os papéis (§6.1); pgadmin/
├── dev/jwt/                       # par de chaves RS256 só de dev (fora do git; produção usa secrets, §4)
├── cmd/decisao/
│   ├── main.go                    # settings, catálogo de permissões, jobs, servidor (desligamento gracioso)
│   ├── privileged.go              # decisao privileged: db/privileged.sql como superusuário (§18.1)
│   ├── seed.go                    # seed-demo (08 §4)
│   ├── gc.go                      # GOGC e GOMEMLIMIT
│   └── pprof.go                   # perfis de benchmark (só com -tags pprof)
├── db/
│   ├── embed.go                   # migrations e privileged.sql embutidos (os testes os aplicam)
│   ├── migrations/                # as do Atlas: o baseline e as seguintes, com o atlas.sum (§18.1)
│   ├── privileged.sql             # o que só um superusuário faz, depois das migrations (§18.1)
│   └── queries/                   # consultas fixas, geradas pelo sqlc em internal/dbq/
└── internal/
    ├── core/                      # base de todos os módulos:
    │                              #   db (pool, app.tenant_id, Read/Begin, §6), settings (§4)
    │                              #   model (Spec, Field, Record, §7.1), resource (CRUD, lixeira, revisões, §8.1)
    │                              #   document (numeração e status, §10), audit (Tx e histórico, §7.2)
    │                              #   access (Caller, Accesses, §5), security (JWT, senhas, tokens opacos)
    │                              #   filters, validation, json, jsonfast, ids, http (paginação, Origin)
    │                              #   problem (§8.2), notfound (página do 404), storage e images (§9)
    │                              #   documents (CNPJ, CPF, GTIN, CEP, UF), mail (outbox, §12)
    ├── server/                    # montagem do echo, middlewares, health e jobs
    ├── tenancy/                   # retenção das empresas (§18.2)
    ├── testdb/                    # o banco dos testes como o de produção: papéis, migrations (09 §3.1)
    ├── auth/                      # signup, signin, refresh, convites, empresa atual; catalog (permissões), seeder (§11)
    ├── users/                     # membros, convites, perfis e permissões
    ├── registers/                 # cadastros (cores, marcas, lojas, unidades, categorias, produtos, parceiros, pagamentos)
    ├── stock/, purchases/         # estoque, transferências, inventário e compras
    ├── sales/, finance/           # vendas, caixa, cobrança, impressão e financeiro; expiração de orçamentos
    ├── serviceorders/             # ordens de serviço
    ├── dashboard/                 # 04 §12.1
    ├── reports/                   # catálogo, consultas, CSV e o gerador de PDF (§17)
    ├── util/                      # /v1/utils (CEP, CNPJ, municípios) e /v1/enums
    ├── docs/                      # o documento gerado pelo huma e o Scalar (§15)
    ├── dbq/                       # código gerado pelo sqlc
    └── demo/                      # seed-demo (08 §4)
```

Ainda não há módulo para os anexos (§9.4).

Cada módulo segue um de dois padrões:

**Cadastro** (CRUD genérico, §8.1): um `Spec` com a tabela, a permissão e os campos, e, quando há regras, uma implementação de `Hooks` (`internal/registers/`).

**Documento com fluxo** (vendas, compras, OS, títulos, transferências, inventários): o `Spec` do documento com os filhos, os ganchos de `Hooks` e as rotas das ações (`complete`, `cancel`, ...), que usam `core/document.go` (número da sequência, status editável, documento travado na transação) e os services de estoque e financeiro (`stock/service.go`, `finance/service.go`) na mesma transação.

Regras:
- Toda escrita roda num `Tx` (`core/audit.go`): a transação da empresa (`core/db.go`), a empresa, o usuário e a revisão do histórico. Regras que envolvem várias entidades recebem o mesmo `Tx`.
- O isolamento entre empresas é a row level security (§6.1): a conexão leva o `app.tenant_id` da empresa do token, e o PostgreSQL só mostra e só aceita as linhas dela. O SQL da API não filtra por `tenant_id`.
- Handlers não contêm regra de negócio além da leitura do corpo e da permissão; delegam para o CRUD genérico, os ganchos ou o service.

## 3. Configuração HTTP: CORS, compressão e middlewares

Middlewares do echo (`internal/server/server.go`), na ordem:

```go
e.HTTPErrorHandler = core.ErrorHandler       // erros e respostas vazias → problem+json (§8.2)
e.Use(requests, core.RequestID, recovered, core.Domain(...)) // log, request id, panic → 500, 403 fora de API_DOMAIN
e.Use(hsts)                                   // só com TLS na própria API (§18.4)
e.Use(middleware.CORSWithConfig(...))         // só com CORS_ENABLED=true
e.Use(middleware.GzipWithConfig(...))         // gzip (nível 1) a partir de 1 KiB, fora os PDFs dos relatórios
e.Use(middleware.BodyLimit(...))              // 413 acima de MAX_BODY_BYTES
// rotas: /v1/*, /health*, /openapi/v1.json, /docs; rota inexistente → 404 (problem+json ou a página, §8.2)
```

- **CORS:** desligado até `CORS_ENABLED=true`. Ligado, aceita as origens `ADMIN_URL` e `WEB_URL`, os métodos `GET`, `POST`, `PUT`, `PATCH`, `DELETE` e `OPTIONS`, com credenciais, e expõe `Link`, `X-Total-Count`, `X-Request-Id`, `Content-Disposition` (nome do arquivo dos relatórios) e `Retry-After`. Desligado, um cliente de navegador só chama a API pela mesma origem: o admin e o frontend em dev usam o proxy do Vite (`/api/*` → `http://localhost:8080`). Os clientes publicados no Cloudflare Pages chamam a API direto (`VITE_API_URL`), então em produção `CORS_ENABLED=true` e as origens precisam estar nas variáveis. O mobile não depende de CORS.
- **Domínio** (`core.Domain`): com `API_DOMAIN` definido (um ou mais nomes separados por vírgula, sem esquema, porta nem caminho), uma requisição cujo `Host` não é um deles responde `403 forbidden_host` em problem+json, antes do CORS e das rotas, inclusive o preflight, a documentação e o 404. A comparação ignora maiúsculas, a porta e o ponto final; subdomínios não passam. Ficam abertos só os `/health*`, que o healthcheck do container chama por `localhost`. O `seed-demo` desliga a checagem na API que sobe no loopback. Vazio (dev e testes): qualquer `Host`. Em produção é obrigatório (`docker-compose.prod.yml`), para que a API não responda pelo IP do servidor nem por um nome apontado para ele por outra pessoa.
- **Compressão:** gzip pelo middleware do echo, no nível 1 e a partir de 1 KiB, quando o cliente envia `Accept-Encoding: gzip`; os PDFs dos relatórios saem sem recompressão. Não há descompressão de requisições.
- **Limite do corpo:** `MAX_BODY_BYTES` (padrão 11 MB), igual para JSON e upload: o corpo que passa do limite responde `413 payload_too_large` em problem+json. O limite fica acima de `MAX_UPLOAD_BYTES` (10 MB) mais o envelope multipart, para que uma imagem de 10 a 11 MB receba o `413` do upload (§9), que informa o tamanho máximo do arquivo.
- **Autenticação:** não há middleware de autenticação. O token é lido pelo `Caller` (`core/access.go`) nos handlers que o pedem, e a permissão é verificada no handler, por `caller.Require("colors.create")` (§5).
- **Proxy reverso:** o `Location` e o `Link` das listas usam `X-Forwarded-Proto` e `X-Forwarded-Host` (senão o esquema da conexão, `https` com TLS na API, §18.4, ou `http`, e o `Host`). O IP gravado no `refresh_token` e no `password_reset_token` é o primeiro de `X-Forwarded-For`, ou o da conexão. O rate limit, que precisaria de um IP confiável, fica na CDN (§8.3).
- **Request id** (`core.RequestID`): usa o `X-Request-Id` do cliente quando é um token seguro (`[A-Za-z0-9._-]{1,64}`); senão gera um UUID. Toda resposta leva o `X-Request-Id`, inclusive as de rota inexistente e de falha de autenticação, e todo problem+json leva o mesmo valor em `requestId` (§8.2). Os erros `5xx` vão para o log com o request id, o método e o caminho (§13).
- **Versão:** a resposta não leva `X-API-Version`; a versão está só no caminho (`/v1`).
- **Timeouts:** não há timeout por requisição; só a espera por conexão do pool (`DATABASE_ACQUISITION_TIMEOUT`, §3.2) e a fila dos PDFs (`REPORT_TIMEOUT_SECONDS`, §17.3).
- **Desligamento:** `Ctrl+C` ou o `SIGTERM` do `docker stop` param de aceitar conexões e esperam as requisições em andamento (`stop_grace_period: 30s` no compose de produção).

### 3.1 Versionamento

- Prefixo `/v1` no caminho de cada grupo de rotas. Mudanças incompatíveis geram rotas em `/v2`; a v1 é mantida por no mínimo 6 meses após o lançamento da v2.
- Mudanças compatíveis (novo campo opcional, novo endpoint) entram na v1.
- Não há header `X-API-Version`: a versão é a do caminho.
- O contrato OpenAPI fica em `/openapi/v1.json` e a Scalar UI em `/docs` (dev e produção). Não há Swagger UI. Detalhes em §15.

### 3.2 Modelo de execução

O servidor é o `net/http` do Go: cada requisição roda na sua goroutine, e o `context` da requisição vai até o banco, o storage, o SMTP e os serviços externos, que a cancelam quando o cliente desiste.

- **Handlers:** operações do huma (`func(ctx, *Input) (*Output, error)`, §15) ou, nos módulos ainda não migrados, funções do echo que devolvem `error`; os erros saem no modelo do huma (§8.2). Banco pelo pgx (SQL escrito à mão ou as consultas do sqlc), storage pelo `minio-go`, SMTP pelo `net/smtp`.
- **Trabalho de CPU** (redimensionar imagem, gerar PDF, hash de senha) roda com vagas limitadas (`IMAGE_MAX_CONCURRENT`, `REPORT_MAX_CONCURRENT`, `PASSWORD_HASH_MAX_CONCURRENT`), para não ocupar todos os núcleos nem a memória (cada hash Argon2id usa 19 MiB, §5.2).
- **Concorrência limitada pelo pool de conexões:** um pool só (`pgxpool`) para todas as empresas, com até `DATABASE_MAX_CONNECTIONS` conexões (padrão 20). Requisições a mais esperam uma conexão; passado `DATABASE_ACQUISITION_TIMEOUT` (padrão 5 s), a resposta é `503 service_unavailable` com `Retry-After: 1`.
- **Escritas por empresa:** cada transação de uma empresa pega antes uma das `TENANT_WRITE_MAX_CONCURRENT` vagas da empresa (padrão 4), sem conexão (`core.WriteSlots`). As escritas de uma empresa já se enfileiram nas linhas que travam até o commit (as sequências dos documentos, os saldos das contas); com as vagas, a fila fica na API e não no pool, e uma rajada de uma empresa não tira as conexões das outras nem das leituras. A espera vai até `DATABASE_ACQUISITION_TIMEOUT` e depois responde `503 service_unavailable`. As transações globais (sem empresa) não usam vagas.
- **Prepared statements:** o pgx prepara e guarda em cache, por conexão, cada consulta executada. As tabelas são as mesmas para todas as empresas, então o mesmo prepared statement serve a todas; a empresa entra pela política (§6.1).
- **Jobs:** goroutines com um intervalo cada (`server.Jobs`, §12).

## 4. Configuração (variáveis de ambiente)

A API lê variáveis de ambiente pela struct `Settings` (`core/settings.go`). Não há perfis: dev e teste mudam só as variáveis. Não há leitura de `.env` nem arquivo de configuração. Um valor inválido (número, booleano ou duração) impede a API de subir, com o nome da variável na mensagem.

```dotenv
DATABASE_URL=postgres://decisao_app:decisao@localhost:5432/decisao   # o papel só com as linhas (§6.1); ou Host=...;Port=...;Database=...;Username=...;Password=...
DATABASE_MAX_CONNECTIONS=20                 # o pool único, de todas as empresas (§3.2, §6.1)
DATABASE_ACQUISITION_TIMEOUT=5S             # espera por conexão do pool antes de 503 (5S, 500MS, 2M, 1H)
# DATABASE_ADMIN_URL: um superusuário, só do comando decisao privileged (§18.1); a API não a lê

WEB_URL=http://localhost:5174               # links de e-mail (convite, reset) e origem do CORS
ADMIN_URL=http://localhost:5173             # origem do CORS, com WEB_URL (§3)
CORS_ENABLED=false
API_DOMAIN=                                 # ex.: api.decisao.net (vírgula para mais de um); outro Host → 403 forbidden_host (§3); vazio: qualquer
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
PASSWORD_HASH_MAX_CONCURRENT=4              # hashes Argon2id simultâneos por instância (19 MiB cada; os demais esperam)
TENANT_WRITE_MAX_CONCURRENT=4               # transações de escrita simultâneas de uma empresa (§3.2)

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

PORT=8080                                   # escuta em 0.0.0.0:PORT
TLS_CERT_FILE=                              # PEM da cadeia do certificado: com TLS_KEY_FILE, HTTPS com HTTP/2 na própria API (§18.4)
TLS_KEY_FILE=                               # PEM da chave; os dois vazios: texto puro (HTTP/1.1 e h2c) para um proxy na frente
LOG_LEVEL=info                              # info, ou debug para registrar cada requisição
TENANT_INACTIVE_DAYS=90                     # dias sem uso até excluir a empresa (mínimo 15; avisos 14 e 7 dias antes, §18.2)
TENANT_RETENTION_ENABLED=true               # o job de retenção (com JOBS_ENABLED)
# GOGC e GOMEMLIMIT, quando dados, prevalecem sobre o padrão da API (§18.3)
```

## 5. Autenticação e autorização

### 5.1 Tokens

| Token | Formato | Duração | Armazenamento no servidor | No cliente |
|-------|---------|---------|---------------------------|-----------|
| Access | JWT **RS256** (`jsonwebtoken`) | 15 min | não armazena | memória (web/admin) / SecureStore (mobile) |
| Refresh | opaco, 32 bytes aleatórios base64url | 30 dias, **rotativo** | `refresh_tokens.token_hash` (SHA-256) | `localStorage` (web/admin) ou SecureStore (mobile) |
| Convite | opaco 32 bytes | 72 h | `invitations.token_hash` | link no e-mail |
| Reset de senha | opaco 32 bytes | 30 min, uso único | `password_reset_tokens.token_hash` | link no e-mail |

Emissão e validação pela struct `Jwt` (`core/security.go`), com a chave privada de `JWT_PRIVATE_KEY_LOCATION`, a pública de `JWT_PUBLIC_KEY_LOCATION`, o `JWT_ISSUER` e o `JWT_AUDIENCE`. Os tokens são compatíveis com os das APIs anteriores (mesmas claims e chaves). A assinatura RS256 de um token é conferida uma vez: o texto do token fica num cache (moka, até 20 000 tokens) com as claims até o `exp`, e as requisições seguintes com o mesmo token não refazem o RSA (no benchmark, a verificação era ~25% da CPU de um GET). Claims do access token:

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

- **Permissões não vão no token** (para não inflar e para refletir mudanças rápido). O `Accesses` (`core/access.go`) carrega o `Access` da membership (perfis, permissões e lojas, lidos nas tabelas da empresa) e o guarda num cache `moka` por 60 s, invalidado nesta instância ao alterar roles/permissões. O handler verifica a **permissão** com `caller.require(&state, "products.read").await?`. O membro com a role `owner` passa em todas.
- O `require` também confere (pelo mesmo cache) que a membership `mid` continua `active` e a empresa não está suspensa; senão responde `403 membership_inactive`.
- **Rotação de refresh:** cada `POST /auth/refresh` revoga o token usado e emite outro na mesma `family_id`. Se um token **já revogado** for reapresentado (reuso), **revogar toda a família** (possível roubo) e retornar 401.
- Signout revoga a família atual. "Sair de todos os dispositivos" revoga todas as famílias do usuário.
- Troca de senha e reset revogam todas as famílias do usuário, exceto a atual (troca) ou todas (reset).

### 5.2 Senhas

- Argon2id (`x/crypto/argon2`, `core/security.go`), parâmetros: `m=19456 KiB, t=2, p=1` (recomendação OWASP), salt aleatório, PHC string em `users.password_hash`, no mesmo formato das APIs anteriores (as senhas já gravadas continuam valendo). Hashes BCrypt (`$2…`) também são aceitos na verificação e trocados por Argon2id no signin. No máximo `PASSWORD_HASH_MAX_CONCURRENT` hashes rodam ao mesmo tempo (em `spawn_blocking`), cada um num buffer de 19 MiB reaproveitado: a memória dos hashes fica fixa em 19 MiB × o limite, e uma rajada de signins (que não exige credencial) espera a vez em vez de esgotar a memória do contêiner.
- Política: mínimo 8 caracteres, ao menos uma letra e um número; rejeitar se igual ao e-mail. Máximo 128.
- Bloqueio progressivo: após 5 falhas, `locked_until = now() + 15 min`. Resposta de login sempre genérica ("E-mail ou senha inválidos").
- `recover-password` sempre responde `202` mesmo se o e-mail não existir (evita enumeração).

### 5.3 Contexto da requisição

Não há um objeto de contexto com usuário, tenant, papéis e IP. Cada parte vem de um lugar:

- **Usuário, membership e empresa:** das claims do token, lidas pelo extrator `Caller` (`sub`, `mid`, `tid`, `sid`); `MaybeCaller` nas rotas em que o token é opcional.
- **Permissões:** o `Caller` carrega o `Access` da membership pelo `Accesses` (perfis, permissões e lojas, em cache de 60 s). O handler testa com `caller.require(&state, "colors.create")` (`403 forbidden` se faltar); o dono passa em todas.
- **Empresa:** `caller.company()` dá a empresa do `tid`, que abre o `Tx` da escrita e entra como parâmetro em todo SQL de tabela de empresa (§6). Nos fluxos sem token da empresa, o service abre o `Tx` com a empresa que acabou de resolver (§6.2).
- **Request id, IP e user agent:** não ficam em contexto. O request id está no header `X-Request-Id` da resposta (§3). O IP e o user agent são lidos da requisição pelo serviço de auth e gravados só no `refresh_token` (o IP também no `password_reset_token`).

- O tenant **nunca** é aceito de header, query ou body — vem somente do token (ou, nos fluxos públicos de auth, do service que acabou de resolver a membership; §6.2).
- Rotas sem token recebem `401` (`unauthorized`, `token_expired`, `token_invalid`) do extrator `Caller`; sem permissão, `403 forbidden` com a permissão no `detail`.

### 5.4 Fluxos

**Signup** (`POST /auth/signup`, público; rate limit na CDN, §8.3):
1. Valida usuário (nome, e-mail, senha, aceite dos termos) e empresa (CNPJ válido, razão social, nome fantasia, regime tributário, telefone, endereço opcional).
2. Se o CNPJ já existe → `409 company_already_registered`. Se o e-mail já existe → `409 email_already_registered` (o usuário deve fazer login e pedir convite ou criar a empresa por `POST /companies` autenticado — v1.1).
3. Numa transação só: grava `company` (o `id` é o CNPJ e passa a ser o tenant; `terms_version = '1'`, a versão atual dos termos) e `custom_user` (com `terms_accepted_at`); depois, na mesma transação e como a empresa nova (§6.2), o `seeder` (`internal/auth/seeder.go`) grava o **seed do tenant** (§11: perfis de sistema e permissões, unidades, contas, formas e condições de pagamento, plano de contas, sequências, loja Matriz e depósito), sem histórico, e a membership do dono com o perfil `owner` (e o `user_company`). Uma falha desfaz tudo. As configurações da empresa ainda são previstas.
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

### 6.1 Regra: as empresas nas mesmas tabelas, sob row level security

- O tenant é o **id da empresa**: o CNPJ (ou CPF) sem máscara, até 14 caracteres alfanuméricos (`company.id`, já preparado para o CNPJ alfanumérico). O claim `tid` do token leva esse id.
- **Tudo em `public`.** As **tabelas globais** (`company`, `custom_user`, `permission`, `user_company`, `refresh_token`, `password_reset_token`, `invitation`, `email_outbox`, `company_deletion`) não têm empresa. As **tabelas de empresa** (46, do `role` ao `audit_record`) têm `tenant_id varchar(14) not null default current_setting('app.tenant_id')`, com FK para `company(id)` `on delete cascade`. O SQL é o mesmo para todas as empresas, e um `insert` da API não informa o `tenant_id`: o default é a empresa da conexão.
- **A política `tenant_isolation`** (`using` e `with check` `tenant_id = current_setting('app.tenant_id', true)`), forçada (`force row level security`) em cada tabela de empresa: uma sessão só lê, altera e grava as linhas do seu `app.tenant_id`, inclusive o dono das tabelas. Sem `app.tenant_id` (as transações globais), nenhuma linha de empresa aparece. Um superusuário, um papel `BYPASSRLS` e as cascatas das FKs não passam pela política.
- **Dois papéis no banco**, nenhum superusuário nem `BYPASSRLS` (`api/docker/init.sql`, `init-prod.sh`; 03 §13): `decisao`, dono do database e das tabelas, que roda as migrations; e `decisao_app`, o da API (`DATABASE_URL`), só com `select`, `insert`, `update` e `delete` (as permissões padrão do dono). Sem DDL, a API não consegue desligar a política.
- **A empresa da conexão** (`internal/core/db.go`): `core.CheckTenant` confere o id (`[0-9A-Z]{12}[0-9]{2}`) antes de ele entrar no SQL, e um pool só (`pgxpool`) atende todas as empresas:
  - uma **escrita** abre a transação com `begin; set local app.tenant_id = '<cnpj>'`, numa ida só ao banco;
  - uma **leitura** não abre transação: cada conexão do pool lembra o `app.tenant_id` de sessão, que só muda quando a empresa muda. Quando muda, não custa uma ida ao banco própria: `select set_config('app.tenant_id', $1, false)` vai num pipeline do pgx (`pgx.Batch`) junto com o primeiro comando da leitura (`pathConn`). O pipeline só serve para um comando que a conexão já preparou; no primeiro uso de um comando numa conexão, a API faz o `set_config` numa ida própria. Cada comando da leitura vê o seu próprio snapshot (a contagem e a página de uma listagem podem ver momentos diferentes). O `SET LOCAL` das escritas volta ao valor de sessão no fim da transação;
  - as consultas das tabelas globais (`DB.Global`) usam o `app.tenant_id` vazio da mesma forma;
  - o total de conexões no PostgreSQL é o do pool (`DATABASE_MAX_CONNECTIONS`), qualquer que seja o número de empresas.
- Um registro de outra empresa não existe para a requisição: responde `404`, como um inexistente.
- **Chaves e ids são por empresa:** as chaves primárias e únicas começam por `tenant_id`, então duas empresas podem ter a cor `RED`, e um `PUT /v1/colors/{id}` da empresa B com o id de um registro da A cria outro registro em B (`201`). A linha de A não muda.
- **Referências entre entidades** são serializadas como id (`"categoryId": "..."`). Há duas barreiras contra o id de um registro de outra empresa:
  - **na API:** o gancho `Validate` do resource confere cada referência na empresa (`internal/registers/products.go`: `Categoria não encontrada.` → `422 validation_error` no campo; membros e convites: `422 invalid_reference`). O mesmo vale para ids recebidos nos corpos das ações;
  - **no banco:** as FKs são compostas, `(tenant_id, <coluna>)`, então uma referência que escape da API é recusada pelo PostgreSQL (`23503`) e responde `409` sem corpo (§8.2).
- `membership.user_id` não tem FK para `custom_user` (criá-la trava `custom_user` até o commit do signup, e signups simultâneos entram em deadlock); `user_company` guarda essa referência com FK.
- **Buscas sob a política:** o PostgreSQL só usa um índice para uma condição antes da política se as funções dela forem `LEAKPROOF`. `db/privileged.sql` marca `search_text` e o `LIKE` (`textlike`), e sem isso a busca `?q=` lê todas as linhas da empresa (§8.1, §18.1).
- **Migrations:** um diretório do Atlas, aplicado antes da API subir (§18.1).
- `internal/e2e/tenancy_test.go` garante que toda tabela com `tenant_id` tem a política forçada, que uma sessão não lê nem grava as linhas de outra empresa mesmo sem passar pela API, e que o papel da API não desliga a política.
- Jobs que percorrem empresas (§12) definem o `app.tenant_id` de cada uma na transação.

### 6.2 Fluxos sem token

Signup, signin, aceite de convite, switch-tenant e reset de senha começam sem empresa no contexto e leem as tabelas globais. Para ler ou gravar dados de uma empresa (`membership`, `role`, o seed), o service passa a empresa que acabou de resolver (o CNPJ do signup, a empresa do convite) ao `Tx`, que define o `app.tenant_id` dela. Como é o mesmo banco, tudo cabe **numa transação só**: uma falha desfaz a empresa, o usuário e o seed juntos, sem compensação. As empresas de um usuário são listadas pela tabela global `user_company`.

- **Signup:** responde `409` se a empresa ou o e-mail já existem; grava empresa, usuário, vínculo e seed (§11) na mesma transação.

## 7. Modelo base, histórico, exclusão e concorrência

### 7.1 Campos padrão (todas as entidades de negócio)

| Coluna | Tipo | Regra |
|--------|------|-------|
| `id` | `UUID PRIMARY KEY` | UUID v7 gerado pela API quando vem vazio (`core.NewID()`, monotônico no processo); um id informado precisa ser v7 (`400` se não for). Aceitar id já atribuído é o que permite restaurar com o mesmo id (§7.3) |
| `created_at` | `TIMESTAMPTZ` | Na criação (`Tx.now`) |
| `created_by` | `UUID` | Na criação, o usuário do token (`Tx.actor`) |
| `updated_at` | `TIMESTAMPTZ` | A cada gravação |
| `updated_by` | `UUID` | A cada gravação |

- **Sem coluna `version`:** não há concorrência otimista (§7.4).
- **Campos de auditoria fora do JSON:** `tenantId`, `createdAt`, `createdBy`, `updatedAt` e `updatedBy` são colunas que o `Spec` não expõe. Eles não aparecem nas respostas e são ignorados no corpo das requisições; quem alterou o quê e quando é lido nas revisões (§7.2). O `PUT` preserva o `createdBy` de quem criou.
- **Validação:** o corpo do `POST` e do `PUT` é conferido pelas regras de cada campo (`core/validation.go`: `core.NotBlank`, `core.NotNull`, `core.Max`, `core.Pattern`, mínimo decimal, e as regras dos filhos); falha → `422 validation_error` com o campo em `errors` (`name`, `models[0].name`), com as mensagens em pt-BR. O corpo é conferido antes da permissão. Hoje: `name` obrigatório e até 255 caracteres em `Color`, `Brand`, `Model` e `Store`; `rgb` opcional no formato `#rgb`, `#rrggbb` ou `#rrggbbaa`; `cnpj` da loja opcional, guardado sem pontuação e checado no gancho da loja (`CNPJ inválido.`).
- **Decimais como string** (`core.Scaled`, `core/json.go`): todo decimal sai como string com a escala da coluna (um `Decimal` com escala 4 → `"12.5000"`, arquivo 01 §5); na entrada, string ou número.
- **Nomes em maiúsculas:** `Color`, `Brand`, `Model` (modelos da marca) e `Store` convertem `name` para maiúsculas antes das regras (`core.TrimUpper` do campo). O nome é gravado e devolvido em maiúsculas (`"red"` → `"RED"`). Por isso:
  - a chave única do nome (`UNIQUE (name)`) não aceita a mesma palavra com outra caixa (`"Red"` e `"red"` dão `409`);
  - a ordenação por `name` é a da forma em maiúsculas;
  - os filtros já não diferenciam maiúsculas (§8.1), então `name=red` encontra `RED`;
  - os clientes mostram o nome como vem da API. Outros campos de texto (`rgb`, `cnpj` da loja) e as demais entidades (perfis, empresa, usuário) gravam o texto como recebido.

```go
var Color = core.Spec{
	Entity:     "Color", // tipo no histórico (audit_record.entity_type) e tag do OpenAPI
	Table:      "color",
	Permission: "colors", // colors.read, colors.create, ...
	Fields: []core.Field{
		name, // obrigatório, até 255, em maiúsculas
		core.F("rgb", "rgb", core.Text).With(core.Pattern("#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})")),
	},
	Hooks: core.NoHooks{}, // Validate, Check, AfterCreate, BeforeDelete (§8.1)
}
```

O id e os carimbos (`created_*`, `updated_*`) são comuns a todos e ficam fora de `fields`. Um campo tem nome JSON, coluna, tipo (`Kind`), regras, transformação, valor padrão e modo (`Mode`: `ReadWrite`, lido do corpo e respondido; `ReadOnly`, respondido e mantido pela API, como `isSystem` e `averageCost`; `Hidden`, gravado e auditado mas fora da API, como a chave de uma imagem; `Derived`, respondido e fora do histórico, como um saldo).

Não há colunas `deleted_at`/`deleted_by`: a exclusão é física e o histórico guarda o registro excluído (§7.3).

### 7.2 Histórico (`audit_revision` e `audit_record`)

Toda entidade de negócio com `Spec` é auditada. Exceções: tabelas imutáveis, que já são o próprio histórico (`stock_movements`, `financial_transactions`, `service_order_status_history`), e derivadas (`stock_balances`, `document_sequence`). O histórico é gravado pelo `Tx` (`tx.audit(...)`, `core/audit.go`), na mesma transação da alteração (no lugar do Envers da API Quarkus).

| Tabela | Colunas | Conteúdo |
|--------|---------|----------|
| `audit_revision` | `id bigint identity`, `timestamp` (epoch em ms), `user_id` | Uma revisão por transação, com o usuário do token (null em escritas sem usuário) |
| `audit_record` | `revision_id`, `entity_type`, `entity_id`, `rev_type` (`0` create, `1` update, `2` delete), `data` (JSON) | O registro inteiro depois da revisão, com as coleções filhas (no `delete`, como foi excluído) |

- O `data` é o JSON do registro sem os carimbos de auditoria e com os campos ocultos que não são de auditoria (caminhos de imagem). Campos sensíveis (`password_hash`, `token_hash`) nunca entram.
- Várias gravações do mesmo registro na mesma transação ficam num único `audit_record` (um create seguido de update continua create).
- As duas tabelas são de empresa, com `tenant_id` (§6.1). Índice `(tenant_id, entity_type, rev_type)` para a lixeira; o histórico de um registro é lido por `(tenant_id, entity_type, entity_id)`.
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

### 7.3 Exclusão, lixeira e restauração

- `DELETE /{r}/{id}` remove a linha (DELETE físico). O `Tx` grava o `audit_record` de `delete` com **todos os dados**. Resposta `204`.

- **Regras de bloqueio** ficam no gancho `before_delete` de cada resource e respondem `409` em problem+json (`code` `cannot_delete`, com o motivo no `detail`). Têm gancho os perfis (os de sistema não podem ser excluídos), lojas, produtos, contas e categorias financeiras, títulos e os documentos com fluxo (só no status editável). As regras do arquivo 04 que eles cobrem:
  - produto com saldo de estoque diferente de zero ou em pedido aberto;
  - categoria com subcategorias ou produtos;
  - parceiro com títulos financeiros em aberto;
  - documentos já concluídos (venda concluída, recebimento confirmado, título pago) — esses devem ser **cancelados/estornados**, não excluídos;
  - loja com depósitos; depósito com saldo.
- Uma exclusão barrada por FK do banco responde **`409 conflict`** (§8.2).
- Filhos (ex.: `sales_order_items`) são excluídos junto com o pai (`on delete cascade` nas migrations e `children` do `Spec`), na mesma transação e, portanto, na **mesma revisão** (o `audit_record` do pai traz os filhos).
- **Lixeira:** `GET /{r}/trash` (permissão `{p}.trash`) lista os registros cuja última revisão é de exclusão (o `audit_record` mais recente de cada id tem `rev_type = 2`), da empresa, da exclusão mais recente para a mais antiga. Cada item tem o mesmo formato do histórico (§7.2): `revision`, `timestamp` (momento da exclusão), `userId` (quem excluiu), `type: "delete"` e `data` (o registro como foi excluído). Paginação como nas listas (`page`, `size`, `X-Total-Count`, `Link`).
- **Restaurar:** `POST /{r}/{id}/restore` (permissão `{p}.trash`) recria a entidade **com o mesmo id** a partir do `data` da revisão de exclusão, junto com os filhos excluídos na mesma revisão. O `Tx` grava uma revisão de criação, que o histórico devolve como `create` (§7.2). Se o registro já existe (não foi excluído ou já foi restaurado) → **`409` sem corpo**. Se violar unicidade (ex.: outro produto com o mesmo SKU) ou uma referência obrigatória não existir mais → **`409` sem corpo** (violação de constraint, §8.2). Na restauração de um membro (`POST /users/{id}/restore`), as respostas de conflito saem em problem+json: o vínculo que não foi excluído (ou já foi restaurado) responde `409 conflict` ("O registro já existe."), e o usuário que já voltou à empresa por outro vínculo responde `409 restore_conflict`.
- O histórico e a lixeira são genéricos (`core/audit.go` lê o `audit_record` pelo `entity` do `Spec`); o CRUD genérico expõe `trash` e `restore` em todo cadastro.
- Arquivos no S3 de registros excluídos **são mantidos** até a limpeza (§9.5), para a restauração recuperar as imagens.
- **Exclusão definitiva das revisões** não é exposta na v1 (somente job de retenção configurável, desligado por padrão).

### 7.4 Concorrência

- **Não há concorrência otimista:** as entidades não têm token de concorrência (coluna `version` ou `xmin`), as respostas não trazem `version` e o `PUT` não a recebe. Duas edições simultâneas do mesmo registro valem na ordem em que chegam: a última sobrescreve a anterior.
- O que mudou e quem mudou fica no histórico (§7.2).

### 7.5 Cache

- **Não há cache de segundo nível** de entidades: toda leitura vai ao banco; as consultas repetidas viram prepared statements (§3.2).
- Os únicos caches são em memória, por instância: as permissões da membership (`Accesses`, 60 s, §5) as assinaturas JWT já conferidas (§18.3) e as consultas externas de CEP/CNPJ/municípios (`Lookups`, `internal/util/lookups.go`). Com várias réplicas, uma mudança de perfil pode levar até 60 s para valer na outra instância.

## 8. Convenções de requisição e resposta

### 8.1 Endpoints CRUD (`Spec` + `core.Routes`) e listagem

Cada cadastro é um `core.Spec` (§7.1) com a tabela, o prefixo das permissões e os campos; `core.Routes` (`core/resource.go`, `core/crud.go`) registra as nove operações no huma, no caminho dado:

```go
func Routes(app *core.App, e *echo.Echo, api huma.API) {
	core.Routes(app, api, "/v1/stores", &Store)
	core.Routes(app, api, "/v1/colors", &Color)
	catalogRoutes(app, e, api) // produtos: CRUD + rotas a mais (imagem, galeria) no mesmo prefixo
}
```

- **O schema do registro é gerado do `Spec`** (`core.SpecSchema`) e registrado pelo `Entity` (`Color`; os filhos como `Entity` + o nome no singular, `BrandModel`): tipos dos `Field` (`Text` → string, `UUID` → string uuid, `Decimal` → string ou número, `DateKind` → date, `InstantKind` → date-time, listas → array), `required` para quem tem `NotNull`/`NotBlank`/`NotEmpty` e não tem valor padrão, `minLength`/`maxLength` das regras `Size`/`Max`, `minimum`/`maximum` dos inteiros, `readOnly` dos campos `ReadOnly`/`Derived`, `nullable` de quem aceita nulo; os campos `Hidden` ficam fora. Propriedades do corpo que não são colunas, lidas pelos ganchos (`record.Body`), se declaram em `Spec.Body` e saem como `writeOnly` (`paymentTermId` e `firstDueDate` do título, `complete` da venda). O schema aceita propriedades a mais (`additionalProperties: true`): o cliente pode devolver o que leu.
- **O huma valida o corpo por esse schema** (422 com `location` do campo) antes do handler; as regras que o schema não diz (padrões com mensagem própria, decimais mínimos, referências na empresa, regras entre campos) continuam em `ReadRecord` e nos ganchos. `page` (≥ 0), `size` (≥ 1) e o id do caminho (UUID) também são validados pelo huma (422 em `query.page`, `path.id`); um id que não é v7 num `PUT` ou num corpo responde `400`.
- **A permissão** de cada operação é do middleware da sessão (`core.Auth`), antes do corpo; a do `PUT` fica no handler, porque depende de o registro existir (`{p}.update` ou `{p}.create`).
- **A resposta** é o registro como `core.Marshal` o escreve (o mesmo JSON de antes), e o documento declara o schema dela.

Ganchos opcionais (interface `Hooks`; `core.NoHooks` traz os padrões): `Validate(tx, caller, record, existing)` (regras antes de gravar, na transação, como conferir as referências na empresa, §6.1), `Check(record, errs)` (regras do corpo que os campos não dizem, conferidas junto com eles), `AfterCreate` (na transação, depois de criar ou restaurar), `BeforeDelete` (bloqueios, §7.3), `AfterWrite` (depois do commit), `Present` (URLs das imagens; esconde campos na resposta, como o custo do produto), `Owner` (registros visíveis só ao dono: as vendas do vendedor, as OS do técnico; os demais saem da lista e respondem `404`) e `Filter` (filtros próprios dos parâmetros de `Extra`, como o `categoryId` com subcategorias de `/products`). No `Spec`: `TrashPermission` (para módulos sem `.trash` no catálogo: os perfis usam `roles.delete` na lixeira e na restauração, e os membros, que não usam o CRUD genérico, usam `users.delete`), `Guard` (uma permissão para todas as ações, como `stock.transfer` nas transferências) e `Search` (campos do `q`). Os documentos com fluxo usam também `core/document.go`: número da sequência, status editável (`core.RequireEditable`) e as ações (`core.BeginAction`/`Finish`) com o documento travado.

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

Campos booleanos, UUID, numéricos e de data (`DateKind`, `InstantKind`) aceitam `eq`, `ne`, `in`, `null` e `nnull`; numéricos e datas também `gt`, `gte`, `lt` e `lte` (`salePrice:gte=10`, `isSupplier=true`, `parentId=0192...`). Um valor que não converte para o tipo do campo → `400`.

**Busca `q`:** nos resources com `search` no `Spec`, `?q=texto` procura o texto (contém) em qualquer desses campos, combinado com os demais filtros, **sem diferenciar maiúsculas nem acentos**: "joao", "JOÃO" e "Joáo" encontram "João". Toda busca `q` passa por `filters::search`/`search_expr` (`core/filters.rs`; na API Go, `core.PushSearch`): os resources genéricos, as OS (código, contato, defeito, cliente e equipamentos), as parcelas e os saldos de estoque. Os filtros por campo (`contains`, `eq` etc.) continuam só sem maiúsculas (`lower()`), como na Go.

- A comparação é `public.search_text(campo) like public.search_text('%texto%') escape '!'`, com `search_text(v) = lower(unaccent(v))` (03 §1). O acento sai antes do `lower()`: no ctype `C` do banco, o `lower()` só muda letras ASCII, e "ÁUREA" não acharia "Áurea".
- A comparação usa `public.search_text` nos dois lados e `like` com escape `!`. A função e as extensões `unaccent` e `pg_trgm` vêm do baseline (`db/migrations`), e o `LEAKPROOF` que deixa a busca usar os índices sob a política vem de `db/privileged.sql` (§6.1, §18.1).
- `%` e `_` digitados são texto, não curinga (`core.SearchPattern` os escapa com `!`).
- As colunas pesquisadas das tabelas grandes têm índice GIN trigram sobre `search_text` (migration `tenant/0008_search.sql`, sobre a expressão `public.search_text(coluna)` com a classe `public.gin_trgm_ops`), então o `like '%x%'` usa o índice: numa tabela de 200 mil linhas, a contagem filtrada levou 0,6 ms. Um texto com menos de 3 caracteres não aproveita o índice.
- Teste: `TestTheSearchIgnoresCaseAndAccents` (`internal/tenancy/tenancy_test.go`).

- **Não há `/search`, `ids` nem `/export`:** as telas de listagem usam o próprio `GET /{r}` com filtros, `q` e `X-Total-Count`.
- **Não há `PATCH`** e não há envelope: item é o objeto, lista é o array.
- Campo de `sort` ou de filtro inexistente (ou, no filtro, uma coleção/array) e operador inválido → `400` (os filtros por campo são lidos da URL pelo `Resolve` do input, não declarados um a um).
- O JSON da entidade é o contrato (camelCase, os nomes dos campos do `Spec`): campos de auditoria ficam fora (§7.1); referências são ids (`categoryId`); campos mantidos pela API são somente leitura (`Mode::ReadOnly`: `averageCost`, `isSystem`; `Mode::Derived`: `currentBalance`), e caminhos de imagem são `Mode::Hidden`, expostos como `imageUrl`/`imageThumbUrl`. Campos condicionados a permissão (`costPrice`, `averageCost`) voltam `null` para quem não tem `products.view_cost` (gancho `present`), e no `PUT` dessa pessoa o custo gravado é mantido.
- As escritas rodam numa transação própria (`Tx`); uma violação de constraint responde `409 conflict` (§8.2).
- Filhos editados junto com o pai (ex.: `addresses[]` do parceiro) são os `children` do `Spec` e vêm no mesmo JSON: o `PUT` altera os que têm id, cria os sem id e remove os que não vieram. A ordem é exclusões, alterações e depois inclusões, para que um filho novo possa usar o valor único (o nome de um modelo) de um que saiu ou foi renomeado na mesma requisição.
- **Documentos com fluxo** (vendas, compras, OS, títulos, transferências, inventários) usam o CRUD genérico com `core/document.go` ou endpoints próprios com as **mesmas convenções**: `GET /{r}` (com filtros, `page`/`size`/`sort` e `X-Total-Count`), `GET /{r}/{id}`, `POST`, `PUT`, `DELETE`, `trash`, `restore`, `revisions` e as ações `POST /{r}/{id}/{acao}`.

### 8.2 Erros (`application/problem+json`, RFC 9457)

Toda falha, de uma operação do huma ou de uma rota que ainda está no echo, sai no **modelo de erro do huma** (`huma.ErrorModel`, RFC 9457). Os handlers devolvem um `error` (`core/problem.go`): um `*Problem`, o conflito do banco (`core.ErrConflict`) ou uma falha interna (`core.Internalf`); `core.ErrorModel` (`core/huma.go`) o converte, e tanto o `huma.NewErrorWithContext` (operações do huma) quanto o `core.ErrorHandler` do echo (roteamento: 404, 405, 413) escrevem o mesmo corpo:

```json
{
  "type": "https://decisao.net/errors/validation_error",
  "title": "Dados inválidos",
  "status": 422,
  "detail": "Um ou mais campos são inválidos.",
  "instance": "6a1f...",
  "errors": [
    { "location": "body.document", "message": "CNPJ inválido." },
    { "location": "body.items[0].quantity", "message": "deve ser maior que 0", "value": "0" }
  ]
}
```

- **O código do erro é o fim do `type`** (`https://decisao.net/errors/<código>`): os clientes decidem por ele. Não há campo `code`.
- **`instance` é o request id**, o mesmo valor do header `X-Request-Id` (§3).
- **`errors` é a lista do huma**, com `location` (`body.<caminho>`, `query.<nome>`, `path.<nome>`, `header.<nome>`, ou `body` para o corpo inteiro), `message` e, quando o huma conhece, `value`. A validação do schema é do huma (mensagens em pt-BR, `core/humamessages.go`); as regras que o schema não expressa ficam no `Resolve` do input (o mecanismo do huma) ou no handler, com a mensagem delas.

| HTTP | Código (fim do `type`) | Quando |
|------|--------|--------|
| 400 | `bad_request` | JSON malformado ou com tipo errado, `Content-Type` que não é JSON (415 quando não é JSON, 413 quando acima do limite) |
| 422 | `validation_error` | Validação: id que não é UUID v7, filtro, ordenação ou paginação inválidos (`detail` diz qual), corpo com campos inválidos |
| 401 | `unauthorized`, `token_expired`, `token_invalid`, `invalid_credentials`, `account_locked` | Auth |
| 403 | `forbidden`, `membership_inactive` | Sem permissão (`detail` informa a permissão) |
| 404 | `not_found` | Inexistente no tenant (nunca revelar que existe em outro tenant) ou rota inexistente |
| 405 | `method_not_allowed` | Método não aceito na rota |
| 406 | `not_acceptable` | `Accept` que a rota não produz |
| 409 | `conflict` (violação de constraint do banco, restauração de registro que já existe), `duplicate`, `cannot_delete`, `restore_conflict`, `last_owner`, `company_already_registered`, `email_already_registered` (e, nos módulos de negócio, `invalid_status`, `insufficient_stock`, `cash_session_required`) | Regras verificadas no código |
| 413 | `payload_too_large` | Upload |
| 415 | `unsupported_media_type` | Tipo de arquivo, ou `Content-Type` que a rota não aceita |
| 422 | `validation_error`, `invalid_reference`, `report_too_large` | Validação |
| 500 | `internal_error` | Sem detalhes internos; logado com o request id |
| 503 | `service_unavailable` | Pool de conexões esgotado, ou vagas de escrita da empresa ocupadas (§3.2), por mais de `DATABASE_ACQUISITION_TIMEOUT` (`Retry-After: 1`) |

Mapeamentos (`core/problem.go`, `core/huma.go`):
- `core.NewProblem(status, code, title, detail)` (e `core.Validation`, `core.Invalid`, `core.Conflict`, `core.Forbidden`, ...) → o modelo com `type` do código. Os campos de `core.Invalid` sem prefixo são do corpo (`body.<campo>`); um parâmetro de consulta ou do caminho se escreve com o prefixo (`query.state`, `path.cnpj`). No `Resolve` de um input do huma, `core.FieldError(location, message, value)`.
- Falha de autenticação → `401`; falta de permissão → `403 forbidden`. Nas operações do huma, a sessão e a permissão são verificadas por um middleware (`core.Auth(permissão)` na operação) **antes** da leitura e da validação do corpo, então um pedido sem sessão recebe `401` mesmo com o corpo inválido.
- Erro do banco de constraint (SQLSTATE `23…`: unicidade `23505`, FK `23503`, check `23514`, mapeado por `core.DBErr`) → **`409 conflict`** (`core.ErrConflict`), com o `detail` genérico; o cliente não recebe o campo em conflito.
- `POST /{r}/{id}/restore` de um registro que já existe → **`409 conflict`**.
- Corpo JSON malformado ou com tipo errado → `400 bad_request`; `Content-Type` que não é JSON → `415`; corpo acima do limite → `413 payload_too_large`.
- **Página HTML do 404:** um `GET` ou `HEAD` a uma **rota inexistente** com `Accept` contendo `text/html` (um navegador) recebe a página do 404, embutida no binário (`internal/core/notfound.html`, `core/notfound.go`): o endereço (escapado), links para `/docs` e `/health` e o request id, em tema claro ou escuro, com `Cache-Control: no-store`. Os clientes da API (`Accept: application/json` ou sem `Accept`), os outros métodos e o `404` de um registro inexistente numa rota que existe continuam com o problem+json. Teste: `internal/core/notfound_test.go`.
- Tempo esgotado na espera por conexão do pool (`DATABASE_ACQUISITION_TIMEOUT`) → `503 service_unavailable` com `Retry-After: 1` (`core.Unavailable`).
- Qualquer outra falha (`core.Internalf`, ou um panic pego pelo middleware `recovered`) → `500 internal_error`, logada com o request id e a causa; a causa não vai para o cliente.

### 8.3 Rate limit (na CDN)

O rate limit **não é feito pela API**: fica nas regras de rate limiting da CDN que fica na frente do servidor. A API não tem filtro de limite, variáveis `RATE_LIMIT_*` nem headers `RateLimit-*`, e não responde `429`.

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
- Ficam fora das regras: `/health/*` (usado pelos healthchecks do Docker, que não passam pela CDN) e `OPTIONS`.
- Um `429` é respondido pela CDN, com `Retry-After`, e não segue o formato problem+json da API (§8.2).

**Clientes:** o cliente da API de cada front trata o `429`: não refaz automaticamente `POST/PUT/DELETE`; em `GET`, refaz uma única vez depois de `Retry-After` se for menor que 5 s. Web, admin e mobile mostram a mensagem "Muitas tentativas. Aguarde N segundos." (nas telas de login, com contagem regressiva no botão).

## 9. Armazenamento de arquivos (S3 compatível)

### 9.1 Abstração

```go
type Storage interface { // core/storage.go
	Put(ctx context.Context, key string, data []byte, contentType, cacheControl string) error
	Delete(ctx context.Context, key string) error
	DeletePrefix(ctx context.Context, prefix string) (int, error) // arquivos de uma empresa excluída (§18.2)
	PresignedGet(key string, ttl time.Duration) string
	PublicURL(key string) (string, bool) // presente se S3_PUBLIC_BASE_URL definido
	Read(ctx context.Context, key string) ([]byte, bool, error) // logo da empresa nos relatórios
}
```

- `S3Storage` usa o `minio-go` (endpoint `S3_ENDPOINT`, região, credenciais estáticas, path style por `S3_FORCE_PATH_STYLE`) e funciona com RustFS, MinIO, Cloudflare R2 e AWS S3 sem mudança de código. As credenciais também podem vir de `AWS_ACCESS_KEY_ID`/`AWS_SECRET_ACCESS_KEY`.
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

- Upload: `PUT /products/{id}/image` (multipart, campo `file`). Também: `/product-categories/{id}/image`, `/stores/{id}/image`, `/companies/current/logo`, `/auth/me/avatar`, `POST /products/{id}/images` (galeria).
- Aceitos (pelo conteúdo, magic bytes): JPEG, PNG, WebP. Máx. 10 MB. Dimensão máx. de entrada 8000×8000.
- Processamento (`core.ProcessImage`, com `disintegration/imaging` e `x/image/webp`, limitado por `IMAGE_MAX_CONCURRENT`, §3.2): corrige orientação EXIF, descarta metadados, redimensiona para no máximo **1600 px** no maior lado e gera **thumbnail 320 px**. Saída em **JPEG** (qualidade 82); imagens com transparência saem em **PNG**. A saída é a mesma das APIs anteriores, então as imagens já gravadas continuam válidas.
- Fluxo transacional (`Images.Replace`, `core/images.go`): 1) faz upload dos objetos novos; 2) atualiza `image_path` na transação; 3) após o commit, apaga os objetos antigos (em caso de falha no passo 2, apaga os novos).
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

- Tabela `document_sequence (key, prefix, next_value, padding)` de cada empresa, chave `(tenant_id, key)` (`core.NextNumber(tx, key)`, `core/document.go`). Chaves: `sales_order`, `sales_quote`, `purchase_order`, `purchase_receipt`, `service_order`, `financial_title`, `stock_transfer`, `inventory_count`.
- Obtém o número dentro da mesma transação com um único `update document_sequence set next_value = next_value + 1 where key = … returning …`: o lock de linha do `UPDATE` evita duplicidade, e cada empresa tem a própria sequência (a primeira venda de toda empresa é `PV-000001`).
- Formato exibido: `prefix + zero-padding` (ex.: `OS-000123`). Coluna `number` guarda o inteiro; `code` guarda o formatado.
- Configurável por tenant em Configurações (prefixo e próximo número, nunca menor que o último usado).

## 11. Seed do tenant (no signup)

O `seeder` (`internal/auth/seeder.go`) grava, na transação do signup, sem histórico e com o `app.tenant_id` da empresa nova (§6.1), os itens abaixo (os de sistema com `is_system = true`, que não podem ser excluídos). Na API Quarkus, o mesmo seed vinha das migrations Flyway de cada schema. Os itens marcados **(previsto)** dependem de tabelas ainda não criadas:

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

`server.Jobs` (`internal/server/server.go`) sobe uma goroutine por job, cada uma com o seu intervalo: e-mails a cada 10 s; limpeza, expiração de orçamentos e retenção das empresas (§18.2) a cada hora. Uma falha vai para o log (`warn`) e não para o laço. Com várias réplicas, todas rodam os laços; cada execução pega `pg_try_advisory_xact_lock(<id do job>)` e sai se não conseguir (`core.SendLock` = 1001, `core.CleanupLock` = 1002, `core.RetentionLock` = 1003, `sales.ExpiryLock` = 1101). Jobs por empresa passam por cada uma (`set_config('app.tenant_id', ...)` na transação). `JOBS_ENABLED=false` desliga todos (testes, que chamam os jobs direto).

| Job | Frequência | Ação |
|-----|-----------|------|
| Envio de e-mails (`core.SendPending`) | 10 s | envia o `email_outbox` pendente, 20 por vez; uma falha é tentada de novo depois de 1, 2, 3 e 4 min, e na 5ª vira `failed` |
| Limpeza de tokens (`core.Cleanup`) | 1 h | apaga refresh/reset/convites expirados há mais de 7 dias |
| Parcelas vencidas | — | **não existe:** a parcela vencida não muda de status; `overdue` é calculado na leitura (`overdue: true`, filtro `overdue=true`) |
| Expiração de orçamentos (`sales.ExpireQuotes`) | 1 h | orçamentos com `valid_until` antes de hoje → `expired`, empresa por empresa, por `UPDATE` direto (sem revisão) |
| Arquivos órfãos | diário | **previsto** (§9.5) |

E-mails são gravados em `email_outbox` na transação de negócio (`core.Enqueue`) e enviados pelo job com o `net/smtp` (`SMTPMailer`; com `MAIL_MOCK=true`, o `MockMailer` só registra no log; as linhas são tomadas com `FOR UPDATE SKIP LOCKED`). O outbox é commitado junto com o negócio, o que garante o envio mesmo se o SMTP falhar no momento.

## 13. Observabilidade

- **Health**: `GET /health`, `GET /health/live` e `GET /health/ready`, com o JSON `status` e `checks`.
  - O live responde `UP` sem consultar nada; o ready e o `/health` fazem `select 1` no banco e respondem `503` com `DOWN` se falhar. **Não** há check do storage.
  - O `HEALTHCHECK` da imagem usa `/health/live`.
- **Logs:** `log/slog` em texto no stderr, com o nível de `LOG_LEVEL` (padrão `info`; `debug` registra cada requisição). Os erros `5xx` levam `request_id`, método e caminho; cada relatório registra linhas, tempo, empresa e usuário. Não há log JSON nem span por requisição com `tenantId` e `userId` (previsto).
- **Métricas:** não há `/metrics`. Previsto, exposto só na rede interna (OpenTelemetry ou `metrics` com exportador Prometheus).

## 14. Testes da API

Implementado (arquivo 09): `go test ./...` em `api/`, sobre um PostgreSQL 18 embarcado (`fergusstrange/embedded-postgres`, binários em `~/.cache/embedded-postgres-go`), com o storage em memória, o e-mail no log e os jobs desligados. O CI roda os mesmos testes, com `gofmt -l` e `go vet ./...`.

- **Multi-tenant** (`internal/tenancy/tenancy_test.go`, `internal/e2e/tenancy_test.go`): o signup grava as linhas da empresa e outra empresa não as vê; sincronizar o catálogo de novo não muda nada; toda tabela de empresa tem a política forçada, e o banco recusa, mesmo sem a API, ler ou gravar as linhas de outra empresa e uma FK para elas; a busca usa os índices trigram sob a política e ignora maiúsculas e acentos; orçamentos vencidos expiram; a retenção avisa duas vezes e exclui a empresa inativa, e um signin ou um refresh zeram a contagem.
- **Contrato** (`internal/tenancy/contract_test.go`): toda rota do documento servido é servida e vice-versa, cada recurso tem os campos do seu `Spec`, e o documento e o Scalar são servidos (§15).
- **Integração por HTTP** (`internal/e2e`): a API num servidor HTTP real (`httptest.NewServer`), com pool próprio por teste e o papel `decisao_app` de produção (`internal/testdb`), e stubs da BrasilAPI, ViaCEP e IBGE. Cobre auth (signup, signin, refresh rotativo, sessões, senhas, bloqueio), convites, membros e perfis, problem+json, o CRUD genérico (filtros, paginação, lixeira, revisões, filhos), cadastros e o seed, parceiros, produtos e imagens, estoque (custo médio, transferências, inventário e 20 saídas concorrentes), compras, vendas e caixa (inclusive 20 vendas paralelas com numeração sem buracos), financeiro, OS, os 16 relatórios em JSON, CSV e PDF (o texto do PDF é lido de volta), o dashboard e os jobs de e-mail. Portados da suíte da API Rust arquivada ([DEPRECATED.md](DEPRECATED.md)).
- **Unitários:** JSON (`core/jsonfast_test.go`), formato das imagens (`core/images_test.go`), página do 404 e problem+json (`core/notfound_test.go`), relatórios e PDF (`reports/reports_test.go`), valor por extenso (`sales/print_test.go`), HTTPS, HTTP/2, h2c e a releitura do certificado (`server/listen_test.go`), e a empresa de demonstração (`demo/demo_test.go`, `tenancy/demo_test.go`).
- **Isolamento gerado pelo OpenAPI** (`internal/e2e/isolation_test.go`): cada rota com parâmetro de caminho, chamada pela empresa B com os ids da empresa A, responde `404`, e as listas de B não mostram nada de A (09 §5.2).
- **Ponta a ponta** (`internal/e2e/journey_test.go`): a jornada completa do arquivo 09 §4 num teste só, com os valores esperados de lá.
- **Fumaça da imagem** (`internal/smoke`, só com `-tags smoke`): no CI, a imagem construída sobe com PostgreSQL, RustFS e Mailpit (`docker-compose.smoke.yml`) e é chamada por HTTP (saúde, domínio, gzip, signup, imagem no S3, PDF e o e-mail por SMTP) antes de ser publicada (09 §8).
- Não há teste de arquitetura nem cobertura mínima.

## 15. OpenAPI e Scalar UI

A API publica o contrato **OpenAPI 3.1** gerado pelo **huma** a partir dos tipos Go das operações e a **Scalar UI**, em dev e em produção, para explorar e testar os endpoints. O documento não fica no repositório: só a API o serve.

### 15.1 O documento

- **Gerado do código:** cada operação é registrada no huma (`huma.Get`, `huma.Post`, ..., `huma.Register`) com um input e um output tipados; parâmetros (`path`, `query`, `header`), corpo, respostas, restrições (`pattern`, `minimum`, `enum`, `maxLength`) e exemplos saem das tags das structs. Uma rota nova entra no documento ao ser registrada: não há o que esquecer.
- **Todas as rotas no huma:** nenhuma parte do documento é escrita à mão. O que o huma não deriva sozinho vem do código: o schema do registro de cada `Spec` (§8.1) e dos seus filhos, o corpo das ações que recebem um pedaço de registro (`core.Accepts`), o multipart dos uploads (`core.RegisterUpload`) e as três respostas do relatório (JSON, CSV, PDF). As respostas que não são registros de um `Spec` são structs tipadas (`InstallmentView`, `MovementView`, `CashSummary`, `AuthResponse`, ...).
- **Peças comuns** (`internal/core/humaio.go`): `core.ID` (o id do caminho), `core.PageParams` (página e tamanho), as saídas `Out`, `PageOf`, `CreatedOf` e `Raw` (um registro já escrito por `Marshal`), `core.Act` e `Action.Done` para as ações sobre um documento (trava, confere que o usuário o vê, grava e responde), `DocumentAction` para as ações sem corpo, `CancelInput` para os cancelamentos com motivo, e os schemas de decimal (texto ou número), dia (`date`) e UUID.
- **Query estrita:** uma operação só aceita os parâmetros de query que declara (`422` com `query.<nome>`), menos a lista de um `Spec`, que confere os filtros por campo ela mesma (§8.1), e a emissão de um relatório, cujos parâmetros vêm do catálogo.
- **Corpo:** um corpo com campo não esperado é `422` (`campo não esperado`); uma ação sem corpo não lê o que vier, e um corpo opcional (signout, conclusão da venda, aceite do convite) pode faltar, mas não ser `null`.
- O documento tem `servers: [{ "url": "/" }]` (a Scalar chama a API na mesma origem em que foi aberta) e o esquema de segurança `bearer` (JWT). A permissão de uma operação do huma aparece na descrição dela.
- `internal/tenancy/contract_test.go` confere que toda rota do documento servido é servida e vice-versa, que os campos de cada recurso são os do seu `Spec`, e que o documento é inteiro: toda referência aponta para um schema que existe e todo `type` é um tipo JSON.

### 15.2 Endpoints de documentação

| Rota | Conteúdo |
|------|----------|
| `GET /openapi/v1.json` | contrato em JSON |
| `GET /docs` (e `/docs/`) | **Scalar UI** (título "decisao.net API"), uma página HTML que lê `/openapi/v1.json`; o script `@scalar/api-reference` vem do jsDelivr, com versão fixa (o navegador precisa de acesso à internet) |

- As rotas são públicas (sem token) e existem em dev e produção.
- **Testar:** chamar `POST /v1/auth/signin` (ou `/v1/auth/signup`), copiar o `accessToken` e informá-lo como token Bearer em **Authentication** na Scalar.

### 15.3 Contrato fora da API

- O contrato não é versionado no repositório: ele é o que a API serve em `/openapi/v1.json`. **Previsto**: o `npm run gen:api` dos clientes a partir dessa URL, e o CI conferir mudanças incompatíveis.
- As respostas não são validadas contra o contrato.
- Os clientes não geram tipos a partir do contrato: o admin declara os tipos à mão (`admin/src/session.ts`, `admin/src/models.ts`).

## 16. Publicação e imagem

A API é um **binário estático** do Go (`CGO_ENABLED=0 go build`), com o GC limitado pelo container (§18.3).

- Build: `api/Dockerfile`, em dois estágios: `go build` no `golang:<versão>-trixie` (os módulos numa camada própria, refeita só quando `go.mod` ou `go.sum` mudam; as migrations e o OpenAPI entram no binário) e execução no `debian:trixie-slim`, com `ca-certificates` (TLS do S3, SMTP e consultas externas) e `curl` (healthcheck). A imagem é construída para a arquitetura da plataforma; o CI constrói `linux/arm64`, a arquitetura do servidor e do runner.
- Execução como o usuário `app` (uid `1654`, não root), porta `8080` (`PORT`), `TZ=America/Sao_Paulo`, `HEALTHCHECK` em `/health/live` (por HTTPS quando a API serve TLS, §18.4).
- As chaves do JWT e as senhas entram por secrets e variáveis (§4), nunca na imagem.
- **Produção** (`api/docker-compose.prod.yml`, projeto `decisao-go`, arquivo 01 §6): uma instância da API com `mem_limit: 512m` e o PostgreSQL 18, sem balanceador; S3 externo. HTTPS com HTTP/2 na própria API (`TLS_CERT_FILE`, `TLS_KEY_FILE`, §18.4) ou num proxy na frente.
- **CI** (`.github/workflows/api.yml`): `gofmt -l`, `go vet ./...`, `go test ./...` e o build da imagem, publicada no Docker Hub (`<DOCKER_USER>/api:latest` e `:<sha>`) só a partir da `main` (arquivo 01 §5); qualquer falha impede a imagem.
- Metas: inicialização < 5 s; RSS em repouso < 256 MB; jornada completa e carga do benchmark dentro de 512 MB.

## 17. Relatórios em PDF

Os relatórios do arquivo 04 §12.2 são emitidos pela API em JSON, CSV ou **PDF**. O PDF é gerado pela própria API (`internal/reports/pdf.go`, sem biblioteca de PDF) e baixado diretamente dela; os clientes não montam esses PDFs.

### 17.1 Fluxo

```
GET /reports/abc-curve?dateFrom=2026-07-01&dateTo=2026-09-30&criterion=revenue&format=pdf
  → internal/reports/reports.go valida parâmetros e permissão
  → a consulta do relatório (internal/reports/catalog.go)   # SQL da empresa (app.tenant_id) → linhas + totais
  → format=json → JSON | format=csv → CSV | format=pdf → o renderizador de pdf.go (relatório, linhas, totais, cabeçalho)
```

- Cada relatório é uma entrada do catálogo (`internal/reports/catalog.go`) com: `id`, título, descrição, nome do arquivo, permissão, orientação, parâmetros e colunas (que alimentam o catálogo `GET /reports`) e a consulta. O catálogo segue a ordem do arquivo 04 §12.2.
- **Colunas:** cada uma tem chave, rótulo (CSV, telas e PDF), tipo (`text`, `money`, `quantity`, `percent`, `integer`, `date`, `datetime`) e se é somada (subtotal por grupo e total). Sem `products.view_cost`, as colunas de custo e margem saem do JSON, do CSV e do PDF. Relatórios agrupados trazem a chave `group` em cada linha.
- **A consulta é a mesma para os três formatos**: o PDF mostra exatamente as linhas e os totais do JSON.
- **Isolamento:** as consultas são SQL escrito à mão, executadas numa leitura com o `app.tenant_id` da empresa do token, e a política só deixa ver as linhas dela (§6.1); as condições `tenant_id = $1` que vieram do modelo antigo viram `true` (`tenantCondition`). O renderizador só recebe as linhas prontas; não acessa o banco.
- Valores calculados (totais, % da curva ABC, classes) são calculados em Go e passados prontos; o renderizador só formata e soma por grupo.

### 17.2 Layout

- Um único renderizador (`internal/reports/pdf.go`) monta todos os relatórios a partir das colunas: não há um template por relatório. Mudar o layout é mudar código Go, coberto pelos testes.
- Esqueleto: cabeçalho da página (logo, nome fantasia, CNPJ formatado, título, filtros aplicados), cabeçalho das colunas repetido em cada página, linhas zebradas, grupo com subtotal (quando agrupado), total geral, mensagem de vazio, notas (linhas que o relatório calcula, como o resumo por classe da curva ABC) e rodapé ("Emitido em … por …" e "Página X de Y").
- **Dados do cabeçalho:** nome e CNPJ da empresa, logo (bytes lidos do storage; ausente → só o nome), título, filtros em texto (ex.: "Período: 01/07/2026 a 30/09/2026 · Critério: faturamento"), momento da emissão no fuso `America/Sao_Paulo` (`companies.timezone` não existe ainda) e o usuário.
- **Formatação pt-BR:** moeda `R$ #.##0,00`, quantidade com as casas da unidade, datas `dd/MM/yyyy`, documentos com máscara, booleanos "Sim"/"Não". Números alinhados à direita.
- Orientação por relatório (retrato ou paisagem, coluna "PDF" da tabela do arquivo 04 §12.2), papel A4, margens de 24 pt, fonte 8 pt no corpo.
- **Fontes:** a Helvetica padrão de todo leitor de PDF, em WinAnsi, com as larguras dos glifos no código: nada é embutido e a acentuação do português sai correta. Um caractere fora do WinAnsi vira um próximo ou `?`.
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
- Geração na própria requisição, com no máximo `REPORT_MAX_CONCURRENT` renderizações simultâneas por instância (um canal de vagas); a espera que passa de `REPORT_TIMEOUT_SECONDS` responde `503 service_unavailable` com `Retry-After: 1`. As rotas `/reports/*` entram na regra `heavy` do rate limit da CDN (§8.3).
- **Previstas** com a observabilidade (§13): as métricas `report_generation_seconds{report,format}` e `report_rows{report}`.

### 17.4 Testes

- `internal/reports/reports_test.go`: formatação pt-BR dos valores, condições só com valor, texto em WinAnsi, quebra de linha e cada relatório do catálogo renderizado com linhas e sem linhas.
- `internal/e2e/reports_test.go`: cada relatório do catálogo em JSON, CSV e PDF com dados reais, os valores do PDF lidos de volta, a visibilidade do vendedor, o isolamento entre empresas, o limite do período e o dashboard.

## 18. Operação da API

### 18.1 Migrations

- **Um diretório versionado do [Atlas](https://atlasgo.io)** (`api/atlas.hcl`, `api/db/migrations`): o baseline `20261108000000_baseline.sql` (as tabelas globais e as de empresa, as extensões `pg_trgm` e `unaccent`, a `search_text` e as 46 políticas) e as migrations seguintes, cada uma um arquivo SQL. O `atlas.sum` é o hash do diretório: uma migration editada ou nova sem `atlas migrate hash` é recusada pelo Atlas e pelo CI (`atlas migrate validate`). O Atlas guarda o que aplicou no schema `atlas_schema_revisions`.
- **A API não migra.** O serviço `migrate` dos composes usa a própria imagem da API (que traz o Atlas e as migrations em `/migrations`) e roda, antes de a API subir:
  1. `atlas migrate apply`, como o dono do database (`decisao`), que aplica só o que falta;
  2. `decisao privileged`, que aplica `db/privileged.sql` como o superusuário de `DATABASE_ADMIN_URL`: o que o dono não pode fazer, hoje o `LEAKPROOF` de `search_text` e `textlike` (§6.1). É idempotente e roda a cada deploy, então refaz o que um restore perde (o `pg_dump` não leva o `LEAKPROOF` de uma função do `pg_catalog`).
- A API só sobe depois do `migrate` (`service_completed_successfully`) e, na partida, sincroniza o catálogo de permissões com o código (`internal/auth/catalog`).
- **Uma mudança no banco** é uma migration nova, escrita à mão (`atlas migrate new <nome>`, depois `atlas migrate hash`; os comandos estão no `api/README.md`). A edição community do Atlas não compara políticas nem funções, então o SQL não é gerado por diferença. Migration aplicada nunca é editada.
- **Uma tabela nova de empresa** leva `tenant_id varchar(14) not null default current_setting('app.tenant_id') references company (id) on delete cascade`, chave primária, únicas e FKs começando por `tenant_id` e a política `tenant_isolation` forçada, como as do baseline. O teste `TestEveryCompanyTableHasRowLevelSecurity` recusa uma tabela com `tenant_id` sem ela.
- O signup não cria nada no schema: grava a empresa e o seed nas tabelas (§6.2, §11).
- Os testes aplicam as migrations e o `privileged.sql` direto (`db.Apply`, `internal/testdb`), num banco novo por execução (09 §3.1).
- Depois de mudar `db/queries` ou as migrations, o código do sqlc é gerado de novo (`api/README.md`); o sqlc lê o schema de `db/migrations`.

### 18.2 Exclusão de empresa inativa

Uma empresa que ninguém usa por `TENANT_INACTIVE_DAYS` (90, mínimo 15) dias é **excluída**. "Uso" é emitir tokens para ela: signin, refresh, switch-tenant, signup e aceite de convite atualizam `company.last_access_at` (o refresh conta, pois uma sessão renovada nunca volta a fazer signin).

- O job (de hora em hora, advisory lock `1003`, desligado com `TENANT_RETENTION_ENABLED=false`) avisa os proprietários ativos por e-mail (`company_inactive`) **14 e 7 dias antes** (dias 76 e 83). Qualquer uso zera a contagem.
- Cada passo espera 7 dias após o aviso anterior: com o job parado, nenhuma empresa é excluída sem os dois avisos.
- A exclusão **não tem volta**: as linhas da empresa em `refresh_token`, `user_company`, `invitation` e os e-mails pendentes, o registro em `company` (as FKs `on delete cascade` levam todas as linhas das tabelas de empresa), e depois os arquivos sob `{cnpj}/` no storage. Os usuários ficam, mesmo os que não têm outra empresa. Cada exclusão fica em `public.company_deletion`.

### 18.3 Jobs, `seed-demo` e desempenho

- **Jobs:** os de §12, cada um percorrendo as empresas; a expiração de orçamentos usa o advisory lock `1101`, a retenção o `1003`.
- **`seed-demo`:** `decisao seed-demo [opções]` (no compose de produção, `docker compose -f docker-compose.prod.yml run --rm api seed-demo`), com as opções e o resultado do arquivo 08 §4; as datas das operações são movidas nas linhas da empresa. 5 das 40 OS caem na última semana, para o quadro de OS ter sempre trabalho em andamento.
- **Desempenho** (benchmark de 2026-11-01, 1 CPU e 1 GB, cargas de leitura, relatórios e mistas): listas e consultas ~610 req/s, relatórios ~320 req/s, dashboard ~105 req/s, com pico de memória de ~210–270 MiB sob signin (Argon2id) e carga mista, longe do limite de 512 MB. Para isso:
  - o JSON é escrito direto num buffer (`internal/core/jsonfast.go`), com o mesmo resultado do `encoding/json`;
  - as leituras não abrem transação (§6.1), e a escrita abre a sua numa ida só ao banco;
  - a assinatura RS256 de um token é conferida uma vez e guardada até a expiração dele (até 20 000 tokens);
  - `numeric` e `uuid` são lidos do formato binário direto em `decimal.Decimal`, `decimal.NullDecimal`, `uuid.UUID` e `uuid.NullUUID` (`internal/core/pgcodecs.go`): o pgx tenta o `sql.Scanner` desses tipos antes dos wrappers do `pgxdecimal` e do `pgxuuid`, e o valor passava por texto (9–20% da CPU de uma leitura no benchmark de 2026-11-06); os valores são os mesmos, inclusive o zero sem escala (`"0"`);
  - o gzip usa o nível 1 (`BestSpeed`): o nível 6 padrão custava até um quarto da CPU de uma leitura e ~1 MB por compressor em uso, para respostas ~12% menores; e só a partir de 1 KiB, porque abaixo disso montar as tabelas de Huffman de cada resposta custa mais que os bytes economizados;
  - o GC roda com `GOGC=200` e um limite de memória de 80% do container (`cmd/decisao/gc.go`; `GOGC` e `GOMEMLIMIT` prevalecem).
- `go build -tags pprof` (ou `docker build --build-arg TAGS=pprof`) adiciona os perfis do `net/http/pprof` na porta 6060, só para benchmarks.

### 18.4 HTTPS e HTTP/2

O servidor (`internal/server/listen.go`, só `net/http`, sem dependência a mais) atende HTTP/1.1 e HTTP/2 nos dois modos:

| Modo | Quando | Protocolos |
|------|--------|-----------|
| **HTTPS na própria API** | `TLS_CERT_FILE` e `TLS_KEY_FILE` (os dois, ou a API não sobe) | TLS 1.2 ou 1.3; HTTP/2 negociado por ALPN (`h2`), HTTP/1.1 para quem não o oferece; texto puro na porta TLS responde `400` |
| **Texto puro** (padrão) | sem os dois | HTTP/1.1 e HTTP/2 sem TLS com conhecimento prévio (h2c), para um proxy na frente que termina o TLS e fala HTTP/2 com a API |

- **Certificado:** os PEM da cadeia (`fullchain.pem`) e da chave, lidos no start (um arquivo inválido impede o start). Um handshake confere, no máximo uma vez por minuto, se os arquivos mudaram e relê o par: a renovação (certbot, acme.sh, a cópia de um certificado de origem da CDN) vale sem reiniciar. Uma renovação pela metade (a cadeia nova com a chave antiga) falha ao carregar: o certificado atual continua e a leitura é tentada de novo no minuto seguinte.
- **HSTS:** com TLS na API, toda resposta leva `Strict-Transport-Security: max-age=31536000`; atrás de um proxy, quem o envia é o proxy.
- **Links:** o `Location` e o `Link` (§6.1, proxy reverso) usam `https` quando a requisição chegou por TLS e não há `X-Forwarded-Proto`.
- **Log:** os erros do `net/http` vão para o slog; um handshake TLS que falha (scanners, clientes sem TLS 1.2) é `debug`, o resto `warn`.
- **Healthcheck da imagem:** `curl -k https://localhost:$PORT/health/live` quando `TLS_CERT_FILE` está definido (o certificado é do domínio, não de `localhost`), senão `http://`.
- Não há redirecionamento da porta 80 para a 443: os clientes (admin, web, app) já usam a URL `https://` da API.
- Testes: `internal/server/listen_test.go` (HTTP/2 e HTTP/1.1 sobre TLS, TLS 1.1 recusado, HSTS, h2c, a releitura do certificado, o esquema dos links e a validação das variáveis).

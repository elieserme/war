# 02 — API (Quarkus + Java 25)

## 1. Dependências (`backend/pom.xml`)

Projeto Maven (`./mvnw`), Java 25, Quarkus na versão estável mais recente com suporte a Java 25. Toda extensão abaixo precisa funcionar em **modo nativo** (§16). O código é **imperativo, executado em virtual threads** (§3.2): não usar as extensões e APIs reativas do Quarkus.

| Extensão / biblioteca | Uso |
|-----------------------|-----|
| `quarkus-rest`, `quarkus-rest-jackson` | Endpoints JAX-RS e JSON |
| `quarkus-hibernate-orm-panache` | Entidades **Panache active record** |
| `quarkus-hibernate-orm-rest-data-panache` | Endpoints CRUD gerados (`PanacheEntityResource`, §8.1) |
| `quarkus-hibernate-envers` | Revisões (auditoria com usuário) e registros excluídos (lixeira/restauração, §7) |
| `quarkus-hibernate-validator` | Validação das entidades e DTOs (Bean Validation) |
| `quarkus-jdbc-postgresql` | Driver PostgreSQL 18 |
| `quarkus-liquibase` | Migrações (`src/main/resources/db/changelog/`) |
| `quarkus-smallrye-jwt`, `quarkus-smallrye-jwt-build` | Validação e emissão do access token JWT |
| `quarkus-smallrye-openapi` | Contrato OpenAPI e Swagger UI (§15) |
| `quarkus-amazon-s3` (Quarkiverse) + `url-connection-client` | Storage S3 compatível (§9) |
| `quarkus-mailer`, `quarkus-qute` | E-mail e templates pt-BR |
| `quarkus-rest-client-jackson` | Proxy de CEP/CNPJ/IBGE |
| `quarkus-cache` | Cache em memória (Caffeine): CEP/CNPJ, permissões da role |
| `quarkus-scheduler` | Tarefas periódicas (§12) |
| `quarkus-smallrye-health`, `quarkus-micrometer-registry-prometheus` | Health checks e métricas |
| `quarkus-logging-json` | Logs estruturados |
| `quarkus-awt` | Processamento de imagem (ImageIO) no binário nativo |
| `quarkus-jasperreports` (Quarkiverse) | Relatórios em PDF com JasperReports, compilação dos `.jrxml` no build e suporte ao modo nativo (§17) |
| `com.bucket4j:bucket4j_jdk17-core` | Rate limit por IP e por usuário (§8.3) |
| `org.bouncycastle:bcprov-jdk18on` | Argon2id para senhas |
| `com.twelvemonkeys.imageio:imageio-webp`, `com.drewnoakes:metadata-extractor` | Leitura de WebP e orientação EXIF |
| Teste: `quarkus-junit5`, `quarkus-junit5-virtual-threads`, `rest-assured`, `quarkus-test-security-jwt`, `swagger-request-validator-restassured`, `assertj` | Testes (§14 e arquivo 09) |

## 2. Estrutura do projeto

```
backend/
├── pom.xml
├── mvnw, .mvn/
├── .env.example                   # lido pelo Quarkus em dev (§4)
├── docker-compose.yml             # postgres, rustfs, mailpit e api (arquivo 01 §6)
├── docker/                        # init do postgres (usuário erp_app) e do bucket
├── openapi/                       # openapi.json e openapi.yaml exportados no build (§15.6)
└── src/
    ├── main/
    │   ├── jasperreports/         # templates .jrxml dos relatórios + _header/_footer (subrelatórios) e _styles.jrtx (§17)
    │   ├── docker/                # Dockerfile.native-micro (produção) e Dockerfile.jvm
    │   ├── resources/
    │   │   ├── application.properties
    │   │   ├── db/changelog/      # db.changelog-master.yaml + changesets em SQL formatado (arquivo 03)
    │   │   ├── templates/email/   # Qute: invite.html, reset-password.html, welcome.html
    │   │   ├── fonts/             # fontes embutidas nos PDFs (extensão de fontes do JasperReports, §17)
    │   │   └── openapi/description.md
    │   └── java/br/com/erp/
    │       ├── common/
    │       │   ├── entity/        # BaseEntity, TenantEntity, @Uuid7 (gerador), AuditFieldsListener
    │       │   ├── br/            # Cnpj, Cpf, Cep, Uf: validadores e @ValidCnpj etc.
    │       │   ├── json/          # ObjectMapperCustomizer: BigDecimal como string, enums snake_case, @RequiresPermission
    │       │   ├── search/        # SearchQuery (page/size/sort/q/filtros), cabeçalhos de paginação
    │       │   ├── error/         # DomainException + ExceptionMappers → application/problem+json
    │       │   ├── sequence/      # próximo número de documento por tenant
    │       │   └── money/         # arredondamento (HALF_UP, 2 casas)
    │       ├── tenancy/           # TenantContext (@RequestScoped), JwtTenantResolver
    │       ├── security/          # JwtIssuer, PasswordHasher, OpaqueTokens, PermissionAugmentor
    │       ├── audit/             # RevisionInfo, RevisionInfoListener, HistoryService, TrashService
    │       ├── http/              # HttpFilters (Vert.x), RequestIdFilter, UserRateLimitFilter, RateLimiter (§8.3), ClientIp
    │       ├── storage/           # Storage, S3Storage, MemoryStorage, ImageProcessor
    │       ├── mail/              # outbox + worker com retry
    │       ├── jobs/              # tarefas agendadas
    │       ├── openapi/           # OASFilter: x-permission, respostas reutilizáveis, tags
    │       └── modules/
    │           ├── auth/          # signup, signin, refresh, signout, recover, reset, change, me, switch-tenant
    │           ├── companies/
    │           ├── users/         # memberships, convites
    │           ├── roles/
    │           ├── stores/
    │           ├── partners/
    │           ├── catalog/       # units, brands, categories, products
    │           ├── inventory/     # warehouses, balances, movements, transfers, counts
    │           ├── purchasing/    # purchase orders, receipts
    │           ├── sales/         # payment methods, payment terms, sales orders, cash sessions
    │           ├── serviceorders/
    │           ├── finance/       # accounts, categories, cost centers, titles, installments, transactions, transfers
    │           ├── attachments/
    │           ├── reports/       # dashboard, catálogo de relatórios, consultas e geração JSON/CSV/PDF (§17)
    │           └── utils/         # cep, cnpj, ibge, enums
    └── test/java/br/com/erp/
        ├── ...                    # @QuarkusTest por módulo e jornadas (arquivo 09)
        └── it/                    # @QuarkusIntegrationTest: as mesmas jornadas contra o binário nativo
```

Cada módulo segue um de dois padrões:

**Cadastro** (CRUD gerado pelo REST Data Panache):

```
modules/catalog/products/
├── Product.java              # @Entity @Audited, extends TenantEntity (active record: Product.find(...), product.persist())
├── ProductResource.java      # interface PanacheEntityResource<Product, UUID> + métodos default (search, trash, restore, revisions, image)
├── ProductService.java       # regras que não cabem na entidade (bloqueio de exclusão, imagem)
└── ProductSummary.java       # record da projeção usada em /search
```

**Documento com fluxo** (vendas, compras, OS, títulos, transferências, inventários):

```
modules/sales/orders/
├── SalesOrder.java, SalesOrderItem.java, SalesOrderPayment.java   # entidades active record
├── SalesOrderResource.java   # classe JAX-RS (@Path("/sales-orders")) com CRUD e ações (complete, cancel, ...)
├── SalesOrderService.java    # regras, máquina de estados, estoque e financeiro na mesma transação
└── dto/                      # records de entrada e saída das ações
```

Regras:
- Lógica de consulta fica na entidade (métodos estáticos do active record: `Product.findBySku(sku)`). Regras que envolvem várias entidades ficam no service, com `@Transactional`.
- **Nunca** usar SQL nativo nem `Session` sem tenant em código de negócio: o filtro de tenant do Hibernate (§6) não se aplica a SQL nativo. Exceções (relatórios agregados) ficam em `modules/reports/`, sempre com `WHERE tenant_id = :tenant` explícito, e são cobertas pelo teste de isolamento. Um teste ArchUnit falha se `createNativeQuery` aparecer fora desse pacote.
- Resources não contêm regra de negócio; delegam para a entidade ou o service.

## 3. Configuração HTTP: CORS, compressão e filtros

Trecho de `application.properties`:

```properties
quarkus.http.root-path=/
quarkus.rest.path=/api/v1
quarkus.http.non-application-root-path=/          # /health, /health/live, /health/ready, /metrics

# CORS: admin e frontend chamam a API pelo navegador
quarkus.http.cors.enabled=true
quarkus.http.cors.origins=${CORS_ALLOWED_ORIGINS}
quarkus.http.cors.methods=GET,POST,PUT,DELETE,OPTIONS
quarkus.http.cors.headers=Authorization,Content-Type,Accept,Accept-Encoding,X-Request-Id
quarkus.http.cors.exposed-headers=Link,X-Total-Count,Location,Content-Disposition,Retry-After,RateLimit-Limit,RateLimit-Remaining,RateLimit-Reset,X-Request-Id
quarkus.http.cors.access-control-max-age=1H
quarkus.http.cors.access-control-allow-credentials=false   # token Bearer, sem cookies

# Compressão das respostas JSON (gzip/deflate conforme Accept-Encoding) e descompressão de requisições
quarkus.http.enable-compression=true
quarkus.http.enable-decompression=true
quarkus.http.compress-media-types=application/json,application/problem+json,text/csv,text/html,application/yaml   # PDF não: já é comprimido

# Proxy reverso: IP real do cliente só de proxies confiáveis (§8.3.2)
quarkus.http.proxy.proxy-address-forwarding=true
quarkus.http.proxy.allow-x-forwarded=true
quarkus.http.proxy.trusted-proxies=${TRUSTED_PROXIES:}

quarkus.http.limits.max-body-size=10M              # uploads; JSON limitado a 2 MB pelo RequestSizeFilter
```

- **CORS:** só as origens de `CORS_ALLOWED_ORIGINS` (admin e frontend), nunca `*`. O preflight é respondido pelo Quarkus antes dos filtros JAX-RS, então não passa por autenticação nem rate limit. O mobile não depende de CORS.
- **Compressão:** a resposta JSON é comprimida quando o cliente envia `Accept-Encoding: gzip` (ou `deflate`). Imagens e PDFs não estão em `compress-media-types` e não são recomprimidos. Os clientes enviam `Accept-Encoding: gzip`.
- **Filtros** (`http/`), na ordem: `HttpFilters` na camada Vert.x (limite do corpo JSON → `413`, rate limit por IP, §8.3) → autenticação JWT (proativa) → `RequestIdFilter` (lê ou gera `X-Request-Id`, põe no `TenantContext`, no MDC e na resposta) → `UserRateLimitFilter` (rate limit por usuário) → resource. Toda resposta leva `X-API-Version: 1`.
- Timeout de requisição: 30 s (`quarkus.http.idle-timeout` e timeout de transação `quarkus.transaction-manager.default-transaction-timeout=30s`).

### 3.1 Versionamento

- Prefixo `/api/v1` (`quarkus.rest.path`). Mudanças incompatíveis geram `/api/v2`; a v1 é mantida por no mínimo 6 meses após o lançamento da v2.
- Mudanças compatíveis (novo campo opcional, novo endpoint) entram na v1.
- Header de resposta `X-API-Version: 1`.
- O contrato OpenAPI fica em `/api/v1/openapi` e o Swagger UI em `/api/v1/docs`. Detalhes em §15.

### 3.2 Modelo de execução: virtual threads, sem programação reativa

A API usa o modelo **imperativo (bloqueante) sobre virtual threads** do Java 25. **Não** usa o modelo reativo do Quarkus.

- **Endpoints:** todo resource JAX-RS é anotado com `@RunOnVirtualThread` (na classe). Cada requisição roda em uma virtual thread própria, com código sequencial: JDBC, Hibernate, S3, SMTP e REST client bloqueiam a virtual thread, não a thread do sistema.
- **Recursos gerados pelo REST Data Panache:** cada método default da interface (`replace`, `remove`, `search`, `trash`, `restore`, `revisions`, imagens) leva `@RunOnVirtualThread`; na interface ela não tem efeito. Os métodos gerados (`list`, `count`, `get`, `add`) não aceitam a anotação (o build recusa) e rodam no worker pool, também bloqueante e nunca no event loop (DECISIONS.md). O `VirtualThreadsTest` (§14) verifica os dois casos.
- **Permitido:** `quarkus-rest` e `quarkus-rest-client` são as extensões padrão do Quarkus 3. Internamente usam o núcleo Vert.x, mas aqui são usadas só com assinaturas síncronas (retorno de objetos comuns), o que é o modelo imperativo.
- **Proibido** (verificado por ArchUnit e pela revisão do `pom.xml`):
  - extensões `quarkus-hibernate-reactive*`, `quarkus-reactive-pg-client`, `quarkus-hibernate-reactive-panache*` e as APIs `ReactiveMailer` e `S3AsyncClient`;
  - tipos `Uni`, `Multi`, `CompletionStage`/`CompletableFuture` como retorno de resources ou services;
  - `@NonBlocking` em resources e código de negócio rodando no event loop do Vert.x.
- **Clientes bloqueantes:** `Mailer` (não `ReactiveMailer`), interfaces síncronas do REST client (CEP/CNPJ/IBGE), `S3Client` síncrono (não `S3AsyncClient`), JDBC/Agroal com Hibernate ORM.
- **O que continua no event loop:** só a camada HTTP do Quarkus (Vert.x), o CORS, a compressão e filtros sem I/O (`HttpFilters`, `RequestIdFilter` e `UserRateLimitFilter`, que trabalham em memória). Código que acessa banco ou rede fora de um resource roda em virtual thread:
  - o `PermissionAugmentor` (que consulta membership e permissões) faz o trabalho em `AuthenticationRequestContext.runBlocking(...)`;
  - jobs agendados usam `@Scheduled` + `@RunOnVirtualThread`;
  - o worker do outbox de e-mail e o processamento após commit também rodam em virtual threads.
- **Concorrência limitada pelos recursos, não pelas threads:** virtual threads são baratas, então o limite real é o pool de conexões (`DATABASE_MAX_CONNECTIONS`). Requisições a mais esperam uma conexão (timeout de aquisição de 5 s → `503`). Trabalho pesado de CPU (redimensionar imagem, gerar PDF) passa por semáforos (`IMAGE_MAX_CONCURRENT`, `REPORT_MAX_CONCURRENT`), para não ocupar todos os carriers.
- **Pinning:** no Java 25, `synchronized` não prende mais a virtual thread ao carrier (JEP 491). Ainda assim, evitar operações longas dentro de `synchronized` e código nativo (JNI), que continuam prendendo. Usar `ReentrantLock` em código novo que precise de exclusão mútua.
- **ThreadLocal:** o contexto da requisição vem do CDI `@RequestScoped` (`TenantContext`) e do MDC, que o Quarkus propaga para a virtual thread da requisição. Não criar `ThreadLocal` com cache por thread (cada requisição tem thread nova; o cache não seria reaproveitado). Se for preciso, usar `ScopedValue`.
- **Build nativo:** virtual threads funcionam no binário nativo (GraalVM/Mandrel 25); os testes da camada B (arquivo 09) cobrem isso.

## 4. Configuração (`.env.example`)

O Quarkus lê o `.env` em dev e as variáveis de ambiente em produção. O `application.properties` referencia estas variáveis (`${VAR}`); perfis `%dev`, `%test` e `%prod` ajustam o resto.

```dotenv
APP_PUBLIC_URL=http://localhost:8080
WEB_URL=http://localhost:5174               # links de e-mail (convite, reset)
ADMIN_URL=http://localhost:5173
CORS_ALLOWED_ORIGINS=http://localhost:5173,http://localhost:5174
MAX_JSON_BODY_BYTES=2097152
MAX_UPLOAD_BYTES=10485760

DATABASE_URL=jdbc:postgresql://localhost:5432/erp
DATABASE_USER=erp_app
DATABASE_PASSWORD=erp_app
DATABASE_MIGRATIONS_USER=erp_owner          # Liquibase roda com o dono das tabelas
DATABASE_MIGRATIONS_PASSWORD=erp_owner
DATABASE_MIGRATE_AT_START=true
DATABASE_MAX_CONNECTIONS=20

JWT_ISSUER=erp-api
JWT_AUDIENCE=erp-clients
JWT_PRIVATE_KEY_LOCATION=file:/run/secrets/jwt-private.pem   # RS256; em dev: classpath:dev/jwt-private.pem
JWT_PUBLIC_KEY_LOCATION=file:/run/secrets/jwt-public.pem
JWT_ACCESS_TTL_SECONDS=900                  # 15 min
REFRESH_TOKEN_TTL_DAYS=30
INVITE_TTL_HOURS=72
PASSWORD_RESET_TTL_MINUTES=30

S3_ENDPOINT=http://localhost:9000           # R2: https://<account_id>.r2.cloudflarestorage.com
S3_REGION=us-east-1                         # R2: auto
S3_BUCKET=erp-files
S3_ACCESS_KEY_ID=rustfsadmin
S3_SECRET_ACCESS_KEY=rustfsadmin
S3_FORCE_PATH_STYLE=true                    # RustFS/MinIO: true; R2: true funciona
S3_PUBLIC_BASE_URL=                         # se definido (CDN/domínio público), URLs são públicas; senão presigned
S3_PRESIGN_TTL_SECONDS=3600
STORAGE_BACKEND=s3                          # s3 | memory (testes)

SMTP_HOST=localhost
SMTP_PORT=1025
SMTP_USERNAME=
SMTP_PASSWORD=
SMTP_TLS=false
MAIL_FROM="ERP <nao-responda@dominio.com.br>"

API_DOCS_ENABLED=true                       # OpenAPI + Swagger UI, inclusive em produção (§15.5)

REPORT_MAX_ROWS=20000                       # acima disso: 422 report_too_large (§17)
REPORT_TIMEOUT_SECONDS=60
REPORT_MAX_CONCURRENT=4                     # gerações de PDF simultâneas por instância
IMAGE_MAX_CONCURRENT=4                      # processamentos de imagem simultâneos por instância
DATABASE_ACQUISITION_TIMEOUT=5S             # espera por conexão do pool antes de 503

RATE_LIMIT_ENABLED=true
TRUSTED_PROXIES=                            # CIDRs separados por vírgula, ex.: 10.0.0.0/8,172.16.0.0/12
RATE_LIMIT_ALLOWLIST=                       # IPs/CIDRs isentos
RATE_LIMIT_MAX_KEYS=100000
RATE_LIMIT_AUTH_STRICT=10/min,burst=5
RATE_LIMIT_AUTH_IDENTITY=5/15min,burst=3
RATE_LIMIT_AUTH_REFRESH=30/min,burst=10
RATE_LIMIT_PUBLIC=30/min,burst=10
RATE_LIMIT_UPLOAD=30/min,burst=10
RATE_LIMIT_HEAVY=10/min,burst=3
RATE_LIMIT_IP_GLOBAL=1200/min,burst=200
RATE_LIMIT_USER_GLOBAL=600/min,burst=100

JOBS_ENABLED=true
EXTERNAL_LOOKUPS_ENABLED=true
QUARKUS_LOG_LEVEL=INFO
QUARKUS_LOG_CONSOLE_JSON=false              # true em produção
```

## 5. Autenticação e autorização

### 5.1 Tokens

| Token | Formato | Duração | Armazenamento no servidor | No cliente |
|-------|---------|---------|---------------------------|-----------|
| Access | JWT **RS256** (SmallRye JWT) | 15 min | não armazena | memória (web/admin) / SecureStore (mobile) |
| Refresh | opaco, 32 bytes aleatórios base64url | 30 dias, **rotativo** | `refresh_tokens.token_hash` (SHA-256) | `localStorage` (web/admin) ou SecureStore (mobile) |
| Convite | opaco 32 bytes | 72 h | `invitations.token_hash` | link no e-mail |
| Reset de senha | opaco 32 bytes | 30 min, uso único | `password_reset_tokens.token_hash` | link no e-mail |

Emissão com `io.smallrye.jwt.build.Jwt` (`smallrye.jwt.sign.key.location`) e validação com `mp.jwt.verify.publickey.location`, `mp.jwt.verify.issuer` e `mp.jwt.verify.audiences`. Claims do access token:

```json
{
  "iss": "erp-api",
  "aud": "erp-clients",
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

- **Permissões não vão no token** (para não inflar e para refletir mudanças rápido). O `PermissionAugmentor` (`SecurityIdentityAugmentor`) carrega as permissões das roles do membro (cache `quarkus-cache`, TTL 60 s, invalidado ao alterar roles/permissões) e as adiciona como roles da `SecurityIdentity`. Assim, `@RolesAllowed("products.read")` e `@MethodProperties(rolesAllowed = "products.read")` verificam a **permissão**. O membro com a role `owner` recebe todas as permissões do catálogo.
- O augmentor também confere (cache 60 s) que a membership `mid` continua `active` e a empresa não está suspensa; senão responde `403 membership_inactive`.
- **Rotação de refresh:** cada `POST /auth/refresh` revoga o token usado e emite outro na mesma `family_id`. Se um token **já revogado** for reapresentado (reuso), **revogar toda a família** (possível roubo) e retornar 401.
- Signout revoga a família atual. "Sair de todos os dispositivos" revoga todas as famílias do usuário.
- Troca de senha e reset revogam todas as famílias do usuário, exceto a atual (troca) ou todas (reset).

### 5.2 Senhas

- Argon2id (BouncyCastle `Argon2BytesGenerator`), parâmetros: `m=19456 KiB, t=2, p=1` (recomendação OWASP), salt aleatório, PHC string em `users.password_hash`.
- Política: mínimo 8 caracteres, ao menos uma letra e um número; rejeitar se igual ao e-mail. Máximo 128.
- Bloqueio progressivo: após 5 falhas, `locked_until = now() + 15 min`. Resposta de login sempre genérica ("E-mail ou senha inválidos").
- `recover-password` sempre responde `202` mesmo se o e-mail não existir (evita enumeração).

### 5.3 Contexto da requisição

```java
@RequestScoped
public class TenantContext {
    UUID userId;          // sub
    UUID membershipId;    // mid
    UUID tenantId;        // tid = companies.id
    Set<String> roles;
    String requestId;
    String ip;            // IP resolvido (§8.3.2)
    String userAgent;

    public boolean can(String permission) { /* SecurityIdentity.hasRole(permission) */ }
}
```

- Preenchido a partir do `JsonWebToken` injetado, depois da validação do token.
- O tenant **nunca** é aceito de header, query ou body — vem somente do token (ou, nos fluxos públicos de auth, do service que acabou de resolver a membership; §6.2).
- Rotas sem token recebem `401` (`unauthorized`, `token_expired`, `token_invalid`) pelo `ExceptionMapper` de `AuthenticationFailedException`; sem permissão, `403 forbidden` com a permissão no `detail`.

### 5.4 Fluxos

**Signup** (`POST /auth/signup`, público, rate limited):
1. Valida usuário (nome, e-mail, senha, aceite dos termos) e empresa (CNPJ válido, razão social, nome fantasia, regime tributário, telefone, endereço opcional).
2. Se o CNPJ já existe → `409 company_already_registered`. Se o e-mail já existe → `409 email_already_registered` (o usuário deve fazer login e pedir convite ou criar a empresa por `POST /companies` autenticado — v1.1).
3. Em uma única transação: cria `companies` (o `id` gerado passa a ser o tenant), define o tenant no `TenantContext`, cria `users`, `company_users` (`is_owner = true`), roles de sistema do tenant, vínculo da role `owner` e o **seed do tenant** (§11).
4. Envia e-mail de boas-vindas (outbox) e retorna os tokens (mesma resposta do signin).

**Signin** (`POST /auth/signin`): `{ email, password, tenantId? }` (`tenantId` = id da empresa).
- Se o usuário tem uma única empresa ativa → emite tokens para ela.
- Se tem várias e `tenantId` não foi enviado → usa `users.last_tenant_id` se ainda válido; senão a primeira em ordem alfabética. A resposta inclui `companies[]` para o cliente oferecer troca.
- `POST /auth/switch-tenant { tenantId }` emite novos tokens para outra empresa do mesmo usuário.

**Convite** (`POST /users/invitations`, permissão `users.invite`): `{ email, name?, roleIds[], storeIds? }` → cria convite e envia e-mail com link `${WEB_URL}/auth/accept-invite?token=...`.
- `GET /auth/invitations/{token}` (público): retorna empresa, e-mail, se o e-mail já tem conta.
- `POST /auth/invitations/{token}/accept`: se o e-mail não tem conta, exige `{ name, password }` e cria o usuário; se tem, exige estar autenticado com aquele e-mail **ou** informar a senha. Cria `company_users` + roles e retorna tokens para o novo tenant.

**Recuperar senha:** `POST /auth/recover-password { email }` → e-mail com `${WEB_URL}/auth/reset-password?token=...`. `POST /auth/reset-password { token, newPassword }`.

**Trocar senha** (autenticado): `POST /auth/change-password { currentPassword, newPassword }`.

### 5.5 Admin

O painel admin chama `GET /auth/me` após o login e só permite acesso se `roles` contiver `admin` ou `owner`. A API **também** valida: rotas de administração (usuários, roles, empresa, configurações) exigem permissões que só as roles `owner`/`admin` têm por padrão.

## 6. Multi-tenant

### 6.1 Regra: discriminador do Hibernate (`@TenantId`)

- O tenant é o **`companies.id` (UUID v7)**. O CNPJ é um atributo da empresa (único), não a chave do tenant.
- `quarkus.hibernate-orm.multitenant=DISCRIMINATOR`. Toda entidade de negócio estende `TenantEntity`, que tem:

```java
@MappedSuperclass
public abstract class TenantEntity extends BaseEntity {
    @TenantId
    @JavaType(UuidStringJavaType.class)   // String no Java, UUID no banco
    @JdbcTypeCode(SqlTypes.UUID)
    @Column(name = "tenant_id", nullable = false, updatable = false)
    @JsonIgnore
    public String tenantId;
}
```

- O atributo é `String` porque o `TenantResolver` do Quarkus devolve `String` e o Hibernate grava esse valor sem conversão; o `UuidStringJavaType` converte de/para a coluna `UUID` (DECISIONS.md).

- O Hibernate preenche `tenant_id` no insert e acrescenta `tenant_id = :tenant` em **toda** consulta HQL/Criteria/Panache dessas entidades. O DTO/JSON de entrada nunca tem `tenantId`.
- O tenant atual vem do `JwtTenantResolver`:

```java
@PersistenceUnitExtension
@RequestScoped
public class JwtTenantResolver implements TenantResolver {
    @Inject TenantContext ctx;

    @Override public String getDefaultTenantId() { return NO_TENANT; }   // UUID nulo: nenhuma linha de negócio é visível
    @Override public String resolveTenantId() {
        return ctx.tenantId() != null ? ctx.tenantId().toString() : NO_TENANT;
    }
}
```

- Sem tenant no contexto (rota pública, job sem tenant), as consultas a entidades de negócio não retornam nada e os inserts falham: **falha segura**.
- Tabelas globais (`companies`, `users`, `permissions`, `refresh_tokens`, `password_reset_tokens`, `email_outbox`) não estendem `TenantEntity`.
- Chaves únicas de negócio são compostas com o tenant: `UNIQUE (tenant_id, sku)`.
- **Referências entre entidades** são serializadas como id (`"categoryId": "..."`). O desserializador resolve o id com uma consulta Panache, que já filtra pelo tenant: id de outro tenant ou inexistente → `422 invalid_reference`. O mesmo vale para ids recebidos em DTOs de ações.
- Jobs que percorrem tenants (§12) definem o tenant no `TenantContext` antes de processar cada empresa.

### 6.2 Fluxos sem token

Signup, signin, aceite de convite, switch-tenant e reset de senha leem tabelas globais (`users`, `companies`, `refresh_tokens`) sem tenant. Para ler ou gravar dados do tenant (`company_users`, `roles`, convites), o service **resolve o tenant primeiro** (pela empresa escolhida, pelo convite encontrado pelo hash do token ou pela empresa recém-criada) e o grava no `TenantContext` antes de qualquer consulta a entidades de negócio. As consultas que precisam cruzar tenants (listar as empresas de um usuário no signin) usam a projeção global `UserCompanies` sobre `company_users` com `WHERE user_id = :user`, no pacote `modules/auth/`, coberta pelo teste de isolamento.

## 7. Modelo base, revisões (Envers), exclusão e concorrência

### 7.1 Campos padrão (todas as entidades de negócio)

| Coluna | Tipo | Regra |
|--------|------|-------|
| `id` | `UUID PRIMARY KEY` | gerado pela API com o gerador `@Uuid7` (UUID v7, estratégia v7 do Hibernate); `DEFAULT uuidv7()` como fallback no banco. O gerador **aceita id já atribuído** (necessário para restaurar, §7.3) |
| `tenant_id` | `UUID NOT NULL REFERENCES companies(id)` | `@TenantId` (§6) |
| `created_at` | `TIMESTAMPTZ NOT NULL` | `@CreationTimestamp` |
| `created_by` | `UUID NULL REFERENCES users(id)` | `AuditFieldsListener` (`@PrePersist`), do `TenantContext` |
| `updated_at` | `TIMESTAMPTZ NOT NULL` | `@UpdateTimestamp` |
| `updated_by` | `UUID NULL REFERENCES users(id)` | `AuditFieldsListener` (`@PreUpdate`) |
| `version` | `BIGINT NOT NULL DEFAULT 0` | `@Version` (concorrência otimista, §7.4) |

```java
@MappedSuperclass
@EntityListeners(AuditFieldsListener.class)
public abstract class BaseEntity extends PanacheEntityBase {
    @Id @Uuid7 public UUID id;
    @Version public Long version;          // Long: null = registro novo (restauração com o mesmo id, §7.3)
    @CreationTimestamp @JsonProperty(access = READ_ONLY) public Instant createdAt;
    @JsonProperty(access = READ_ONLY) public UUID createdBy;
    @UpdateTimestamp @JsonProperty(access = READ_ONLY) public Instant updatedAt;
    @JsonProperty(access = READ_ONLY) public UUID updatedBy;
}
```

Não há colunas `deleted_at`/`deleted_by`: a exclusão é física e o Envers guarda o registro excluído (§7.3).

### 7.2 Revisões com Envers

Toda entidade de negócio é `@Audited`. Exceções: tabelas imutáveis, que já são o próprio histórico (`stock_movements`, `financial_transactions`, `service_order_status_history`), e derivadas (`stock_balances`, `document_sequences`). Configuração:

```properties
quarkus.hibernate-envers.store-data-at-delete=true              # o registro excluído fica completo na tabela _aud
quarkus.hibernate-envers.audit-strategy=org.hibernate.envers.strategy.internal.ValidityAuditStrategy
quarkus.hibernate-envers.global-with-modified-flag=true         # colunas <campo>_mod: campos alterados sem diff caro
quarkus.hibernate-envers.track-entities-changed-in-revision=true
quarkus.hibernate-envers.audit-table-suffix=_aud
quarkus.hibernate-envers.revision-field-name=rev
quarkus.hibernate-envers.revision-type-field-name=revtype
```

**Entidade de revisão** (tabela `revinfo`, DDL no arquivo 03): uma revisão por transação, com o usuário.

```java
@Entity
@Table(name = "revinfo")
@RevisionEntity(RevisionInfoListener.class)
public class RevisionInfo {
    @Id @GeneratedValue(strategy = SEQUENCE, generator = "revinfo_seq") @RevisionNumber
    public Long id;                       // exigência do Envers: número sequencial (única chave não UUID do modelo)
    @RevisionTimestamp public Instant timestamp;
    public UUID tenantId;
    public UUID userId;
    public String userName;
    public String requestId;
    public String ip;
    @ElementCollection @JoinTable(name = "revchanges") @ModifiedEntityNames
    public Set<String> modifiedEntityNames;
}
```

- `RevisionInfoListener` lê o `TenantContext` (usuário, tenant, request id, IP).
- Campos sensíveis nunca entram nas revisões: `@NotAudited` em `password_hash`, `token_hash`, `mfa_secret`.
- As tabelas `<tabela>_aud` (com `tenant_id`, `rev`, `revtype`, `revend` e as colunas `_mod`) são criadas pelo Liquibase, nunca pelo Hibernate (`quarkus.hibernate-orm.schema-management.strategy=validate` nos perfis `dev`, `test` e `prod`).
- **Isolamento:** as consultas do `AuditReader` sempre acrescentam `AuditEntity.property("tenantId").eq(ctx.tenantId())`, e a lista global usa `revinfo.tenant_id`. O teste de isolamento cobre histórico e lixeira.

**Histórico de um registro** — `GET /{r}/{id}/revisions` (permissão `{p}.audit`), mais recente primeiro:

```json
[
  {
    "rev": 1842,
    "action": "update",
    "changedFields": ["salePrice", "name"],
    "changes": { "salePrice": { "from": "10.00", "to": "12.50" }, "name": { "from": "Cabo USB", "to": "Cabo USB-C" } },
    "user": { "id": "0192f5...", "name": "Maria Souza" },
    "requestId": "6a1f...",
    "ip": "200.10.20.30",
    "at": "2026-10-20T13:02:11Z"
  }
]
```

- `action` vem do `revtype` (`ADD` → `create`, `MOD` → `update`, `DEL` → `delete`); um `ADD` depois de um `DEL` do mesmo id é `restore`. `changedFields` vem das colunas `_mod`; `changes` compara com a revisão anterior.
- Paginação como nas listas (§8.1), com `X-Total-Count`. `?includeChildren=true` inclui as revisões dos filhos (ex.: itens de uma venda), agrupando por `entity`.
- `GET /audit-logs` (permissão `audit.read`) lista as revisões do tenant (`revinfo` + `revchanges`) com filtros `entity`, `recordId`, `userId`, `action`, `dateFrom`, `dateTo`.

### 7.3 Exclusão, lixeira e restauração

- `DELETE /{r}/{id}` faz `entity.delete()` (DELETE físico). O Envers grava a revisão `DEL` com **todos os dados** (`store-data-at-delete`). Resposta `204`.
- **Regras de bloqueio** (retornam `409 cannot_delete` com motivo), verificadas no service antes do delete:
  - produto com saldo de estoque diferente de zero ou em pedido aberto;
  - categoria com subcategorias ou produtos;
  - parceiro com títulos financeiros em aberto;
  - documentos já concluídos (venda concluída, recebimento confirmado, título pago) — esses devem ser **cancelados/estornados**, não excluídos;
  - loja com depósitos; depósito com saldo.
  - Referências restantes são barradas pela FK do banco (`23503` → `409 cannot_delete`).
- Filhos (ex.: `sales_order_items`) são excluídos junto com o pai (`cascade = ALL`, `orphanRemoval = true`), na mesma transação e, portanto, na **mesma revisão**.
- **Lixeira:** `GET /{r}/trash` (permissão `{p}.trash`) lista as entidades cuja última revisão é `DEL` (`revtype = DEL` e `revend IS NULL` na estratégia de validade), do tenant atual, ordenadas pela data da revisão (desc), com `deletedAt`, `deletedBy { id, name }` e os dados do registro. Paginação como nas listas.
- **Restaurar:** `POST /{r}/{id}/restore` (permissão `{p}.trash`) recria a entidade **com o mesmo id** a partir do snapshot da revisão `DEL`, junto com os filhos excluídos na mesma revisão. O Envers grava uma revisão `ADD` (exibida como `restore`). Se violar unicidade (ex.: outro produto com o mesmo SKU) → `409 restore_conflict` com o campo em conflito. Se uma referência obrigatória não existir mais (ex.: categoria excluída) → `409 restore_dependency`.
- O `TrashService` é genérico (recebe a classe da entidade); cada resource de cadastro expõe `trash` e `restore` como métodos default chamando-o.
- Arquivos no S3 de registros excluídos **são mantidos** até a limpeza (§9.5), para a restauração recuperar as imagens.
- **Exclusão definitiva das revisões** não é exposta na v1 (somente job de retenção configurável, desligado por padrão).

### 7.4 Concorrência otimista

- Respostas de item incluem `version`.
- `PUT` exige `version` no corpo. Se divergir da versão atual, o Hibernate lança `OptimisticLockException` → `409 version_conflict` com a versão atual.
- Clientes enviam sempre a `version` do registro carregado no formulário.

## 8. Convenções de requisição e resposta

### 8.1 Endpoints CRUD (REST Data Panache), listagem e busca

Cadastros usam recursos gerados:

```java
@ResourceProperties(path = "products", rolesAllowed = "products.read")
public interface ProductResource extends PanacheEntityResource<Product, UUID> {

    @MethodProperties(rolesAllowed = "products.create") Product add(Product product);
    @MethodProperties(exposed = false) Product update(UUID id, Product product);   // substituído abaixo
    @MethodProperties(exposed = false) boolean delete(UUID id);                    // substituído abaixo

    @PUT @Path("/{id}") @RolesAllowed("products.update")
    default Product replace(@PathParam("id") UUID id, @Valid Product product) {
        return service().replace(id, product);       // 404 se não existir (o update gerado faria upsert)
    }

    @DELETE @Path("/{id}") @RolesAllowed("products.delete")
    default void remove(@PathParam("id") UUID id) { service().delete(id); }   // regras de bloqueio (§7.3)

    @GET @Path("/search") @RolesAllowed("products.read")
    default Response search(@BeanParam SearchQuery query) { return Search.of(Product.class, ProductSummary.class, query); }

    @GET @Path("/trash") @RolesAllowed("products.trash")
    default Response trash(@BeanParam PageQuery page) { return trash().list(Product.class, page); }

    @POST @Path("/{id}/restore") @RolesAllowed("products.trash")
    default Product restore(@PathParam("id") UUID id) { return trash().restore(Product.class, id); }

    @GET @Path("/{id}/revisions") @RolesAllowed("products.audit")
    default Response revisions(@PathParam("id") UUID id, @BeanParam PageQuery page) { return history().of(Product.class, id, page); }
}
```

| Rota (gerada ou default) | Comportamento |
|--------------------------|---------------|
| `GET /{r}?page=0&size=20&sort=name,-createdAt&active=true` | **Gerada.** Array JSON. `page` começa em **0**; `size` padrão 20, máximo 100; `sort` com campos separados por vírgula (prefixo `-` = desc); parâmetros com nome de campo filtram por igualdade. Cabeçalhos `Link` (`first`, `prev`, `next`, `last`) |
| `GET /{r}/count` | **Gerada.** Total de registros (com os mesmos filtros de igualdade) |
| `GET /{r}/{id}` | **Gerada.** Objeto JSON; `404` se não existir no tenant |
| `POST /{r}` | **Gerada.** `201` + `Location` + objeto criado |
| `PUT /{r}/{id}` | **Default.** Substitui os campos editáveis; exige `version`; `200` + objeto; `404` se não existir |
| `DELETE /{r}/{id}` | **Default.** `204`; regras de bloqueio (§7.3) |
| `GET /{r}/search?q=cabo&page=0&size=20&sort=-createdAt&salePrice.gte=10&salePrice.lte=50&categoryId=...` | **Default.** Telas de listagem: busca textual `q` (campos definidos do recurso, `ILIKE` com `f_unaccent` + índice `pg_trgm`), filtros da whitelist do recurso (igualdade, `.gte`, `.lte`, `.in` separados por vírgula) e `ids=a,b,c`. Retorna array de projeções (`ProductSummary`, com nomes de referências já resolvidos) e o cabeçalho `X-Total-Count` |
| `GET /{r}/trash`, `POST /{r}/{id}/restore`, `GET /{r}/{id}/revisions` | **Default.** §7.2 e §7.3 |

- **Não há `PATCH`** e não há envelope: item é o objeto, lista é o array. Totais em `GET /{r}/count` (lista gerada) ou `X-Total-Count` (`/search`, lixeira, revisões).
- Campos `sort` e filtros fora da whitelist do recurso → `400 bad_request`.
- O JSON da entidade é o contrato: `tenantId` é `@JsonIgnore`; campos de auditoria são `READ_ONLY`; referências são ids (`categoryId`); campos condicionados a permissão (`costPrice`, `averageCost`) têm `@RequiresPermission("products.view_cost")` e o serializador os omite (e o desserializador os ignora) para quem não tem a permissão.
- Filhos editados junto com o pai (ex.: `addresses[]` do parceiro) são `@OneToMany(cascade = ALL, orphanRemoval = true)` e vêm no mesmo JSON.
- **Documentos com fluxo** (vendas, compras, OS, títulos, transferências, inventários) usam resources JAX-RS próprios (classe `@Path`) com as **mesmas convenções**: `GET /{r}` (com `q`, filtros, `page`/`size`/`sort` e `X-Total-Count`), `GET /{r}/{id}`, `POST`, `PUT`, `DELETE`, `trash`, `restore`, `revisions` e as ações `POST /{r}/{id}/{acao}`.

### 8.2 Erros (`application/problem+json`, RFC 9457)

`ExceptionMapper`s em `common/error/` convertem toda falha, inclusive as dos recursos gerados, em:

```json
{
  "type": "https://api.dominio.com.br/errors/validation_error",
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
| 400 | `bad_request` | JSON malformado, parâmetro inválido |
| 401 | `unauthorized`, `token_expired`, `token_invalid`, `invalid_credentials`, `account_locked` | Auth |
| 403 | `forbidden`, `membership_inactive` | Sem permissão (`detail` informa a permissão) |
| 404 | `not_found` | Inexistente no tenant (nunca revelar que existe em outro tenant) |
| 409 | `conflict`, `version_conflict`, `duplicate`, `cannot_delete`, `restore_conflict`, `restore_dependency`, `invalid_status_transition`, `insufficient_stock`, `cash_session_closed` | Regras |
| 413 | `payload_too_large` | Upload |
| 415 | `unsupported_media_type` | Tipo de arquivo |
| 422 | `validation_error`, `invalid_reference`, `report_too_large` | Validação |
| 429 | `rate_limited` | Rate limit (`Retry-After`) |
| 500 | `internal_error` | Sem detalhes internos; logar com request id |

Mapeamentos: `ConstraintViolationException` → `422 validation_error` (caminho da propriedade em `errors`); `OptimisticLockException` → `409 version_conflict`; `ConstraintViolationException` do Hibernate/`PSQLException` com SQLState `23505` → `409 duplicate` (com o campo, pelo nome da constraint), `23503` → `422 invalid_reference` (insert/update) ou `409 cannot_delete` (delete), `23514` → `422 validation_error`; `DomainException(code, status, detail)` → como declarado.

### 8.3 Rate limit por IP (e por usuário)

Toda requisição à API passa por rate limit **por IP do cliente**. Rotas autenticadas têm, além disso, um limite **por usuário**. As duas verificações são independentes: a requisição é recusada se estourar qualquer uma.

#### 8.3.1 Implementação

- `RateLimiter` com **Bucket4j**, chamado em duas camadas: faixas por IP no filtro Vert.x `HttpFilters` (antes da autenticação; cobre também `/openapi` e `/docs`) e faixas por usuário no `UserRateLimitFilter` (`@ServerRequestFilter` não bloqueante, depois da autenticação). `auth_identity` é verificado pelo resource de auth, que conhece o e-mail. Um bucket (token bucket com burst) por faixa e chave, guardados em cache Caffeine com expiração por inatividade e no máximo `RATE_LIMIT_MAX_KEYS` (padrão 100.000) chaves.
- A faixa vem de uma tabela rota → faixa (`RateLimitBands`), não de anotações, para cobrir também os recursos gerados.
- **Usuário:** a chave por usuário é `sub` + `tid` do JWT já validado. Sem token válido, só o limite por IP se aplica (e a autenticação responde `401`).
- O relógio do Bucket4j (`TimeMeter`) é injetável, para os testes avançarem o tempo.

#### 8.3.2 Identificação do IP

1. O IP é o da conexão, já corrigido pelo Quarkus a partir de `X-Forwarded-For`/`Forwarded` **somente** quando a conexão vem de `quarkus.http.proxy.trusted-proxies` (`TRUSTED_PROXIES`: load balancer, proxy reverso, rede da Cloudflare). Atrás da Cloudflare, `ClientIp` usa `CF-Connecting-IP` se a conexão vier de um proxy confiável.
2. Headers de IP enviados por conexões que **não** vêm de um proxy confiável são ignorados, para impedir que o cliente escolha o próprio IP.
3. **IPv6** é agrupado pelo prefixo `/64` (um mesmo dispositivo troca de endereço dentro do prefixo). IPv4 usa o endereço completo.
4. O IP resolvido vai para o `TenantContext` (`ip`), para a revisão do Envers (`revinfo.ip`) e para o MDC dos logs.

#### 8.3.3 Faixas de limite (padrões, configuráveis por variável de ambiente)

| Faixa | Rotas | Chave | Limite | Burst |
|-------|-------|-------|--------|-------|
| `auth_strict` | `POST /auth/signin`, `/auth/signup`, `/auth/recover-password`, `/auth/reset-password`, `/auth/invitations/{token}/accept`, `GET /auth/invitations/{token}` | IP | 10/min | 5 |
| `auth_identity` | `POST /auth/signin` e `/auth/recover-password` | e-mail informado (normalizado, em hash SHA-256) | 5 por 15 min | 3 |
| `auth_refresh` | `POST /auth/refresh` | IP | 30/min | 10 |
| `public` | `GET /utils/cep/*`, `GET /utils/cnpj/*` sem token, `/openapi`, `/docs` e demais rotas públicas | IP | 30/min | 10 |
| `upload` | rotas multipart (`/image`, `/images`, `/attachments`, `/avatar`, `/logo`, `/signature`) | IP | 30/min | 10 |
| `heavy` | `/reports/*`, `*/export`, `/products/import` | usuário | 10/min | 3 |
| `ip_global` | todas as rotas `/api/v1/*` | IP | 1.200/min | 200 |
| `user_global` | todas as rotas autenticadas | usuário (`sub` + `tid`) | 600/min | 100 |

- A requisição é verificada na faixa específica (se houver) **e** sempre em `ip_global` (e em `user_global` se estiver autenticada).
- `auth_identity` conta só pelo e-mail, sem o IP: assim, 4 recuperações do mesmo e-mail a partir de 4 IPs resultam em `429` (arquivo 09 §5.5).
- O limite global por IP é alto de propósito: no Brasil, muitos usuários móveis saem pelo mesmo IP (CGNAT das operadoras) e todos os caixas de uma loja costumam compartilhar um IP. Quem protege contra abuso de um usuário autenticado é o `user_global`; o `ip_global` barra inundações e clientes anônimos.
- Excluídas do rate limit: `/health/*`, `/metrics`, `OPTIONS` e IPs em `RATE_LIMIT_ALLOWLIST`.
- O rate limit **não substitui** o bloqueio progressivo de conta (§5.2), que fica no banco e vale entre réplicas.

#### 8.3.4 Resposta

Toda resposta das rotas com limite inclui os headers da faixa com a menor capacidade restante (proporcional ao burst), exceto `auth_identity`, no formato do draft IETF *RateLimit header fields*:

```
RateLimit-Limit: 10
RateLimit-Remaining: 3
RateLimit-Reset: 42          # segundos até liberar
```

Ao estourar o limite: `429 Too Many Requests` + `Retry-After: <segundos>` e corpo `application/problem+json`:

```json
{
  "type": "https://api.dominio.com.br/errors/rate_limited",
  "title": "Muitas requisições",
  "status": 429,
  "code": "rate_limited",
  "detail": "Limite de requisições atingido. Tente novamente em 42 segundos.",
  "scope": "auth_strict",
  "retryAfterSeconds": 42,
  "requestId": "6a1f..."
}
```

- Os headers `RateLimit-*` e `Retry-After` estão em `quarkus.http.cors.exposed-headers` (§3), e o `429` sai com os headers de CORS, então o navegador consegue lê-lo.
- Cada `429` gera log `WARN` com IP, usuário (se houver), faixa e rota, e incrementa a métrica `rate_limited_total{scope}`.

#### 8.3.5 Múltiplas réplicas

- Na v1 os buckets ficam **em memória por instância**. Com N réplicas atrás do balanceador, o limite efetivo é até N × o configurado. Isso é aceitável porque o bloqueio de conta (§5.2) é global.
- Para limite exato entre réplicas, trocar o armazenamento dos buckets por um `ProxyManager` distribuído do Bucket4j (PostgreSQL ou Redis), sem mudar o filtro.

#### 8.3.6 Clientes

O cliente da API de cada front (`src/api/`) trata o `429`: não refaz automaticamente `POST/PUT/DELETE`; em `GET`, refaz uma única vez depois de `Retry-After` se for menor que 5 s. Web, admin e mobile mostram a mensagem "Muitas tentativas. Aguarde N segundos." (nas telas de login, com contagem regressiva no botão).

## 9. Armazenamento de arquivos (S3 compatível)

### 9.1 Abstração

```java
public interface Storage {
    void put(String key, byte[] bytes, String contentType, String cacheControl);
    void delete(String key);
    String presignedGet(String key, Duration ttl, String downloadName);
    Optional<String> publicUrl(String key);   // presente se S3_PUBLIC_BASE_URL definido
}
```

- `S3Storage` usa o `S3Client` e o `S3Presigner` do `quarkus-amazon-s3`, com `quarkus.s3.endpoint-override=${S3_ENDPOINT}`, região, credenciais estáticas e `quarkus.s3.path-style-access=${S3_FORCE_PATH_STYLE}`, com o cliente HTTP `url-connection` (compatível com o modo nativo). Funciona com RustFS, MinIO, Cloudflare R2 e AWS S3 sem mudança de código.
- `MemoryStorage` para testes (`STORAGE_BACKEND=memory`).

### 9.2 Chaves (caminhos)

O banco guarda **somente a chave** (ex.: `image_path`), nunca a URL completa. `{tenant_id}` é o id da empresa.

```
{tenant_id}/{entidade}/{id_do_registro}/{uuid_v7}.{ext}
{tenant_id}/{entidade}/{id_do_registro}/{uuid_v7}_thumb.jpg

ex.: 0192f5e0-7c1a-7b3e-9a10-3c4d5e6f7a8b/products/0192f5e0-.../0192f6aa-....jpg
     0192f5e0-7c1a-7b3e-9a10-3c4d5e6f7a8b/service-orders/0192f7.../attachments/0192f7bb-....pdf
     0192f5e0-7c1a-7b3e-9a10-3c4d5e6f7a8b/company/logo/0192f7cc-....png
```

### 9.3 Imagens (produto, galeria, categoria, loja, logo da empresa, avatar)

- Upload: `PUT /products/{id}/image` (multipart, campo `file`, `@RestForm FileUpload`). Também: `/product-categories/{id}/image`, `/stores/{id}/image`, `/companies/current/logo`, `/auth/me/avatar`, `POST /products/{id}/images` (galeria).
- Aceitos (pelo conteúdo, magic bytes): JPEG, PNG, WebP. Máx. 10 MB. Dimensão máx. de entrada 8000×8000.
- Processamento (`ImageProcessor`, ImageIO + TwelveMonkeys, na virtual thread da requisição, limitado por `IMAGE_MAX_CONCURRENT`, §3.2): corrige orientação EXIF, descarta metadados, redimensiona para no máximo **1600 px** no maior lado e gera **thumbnail 320 px**. Saída em **JPEG** (qualidade 0,82); imagens com transparência saem em **PNG**. (O ImageIO não grava WebP sem biblioteca nativa, o que quebraria o build nativo.)
- Fluxo transacional: 1) faz upload dos objetos novos; 2) atualiza `image_path` na transação; 3) após commit (`TransactionSynchronizationRegistry`/evento `@Observes(during = AFTER_SUCCESS)`), apaga os objetos antigos (em caso de falha no passo 2, apaga os novos).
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

- Tabela `document_sequences (tenant_id, key, prefix, next_value, padding)`. Chaves: `sales_order`, `sales_quote`, `purchase_order`, `purchase_receipt`, `service_order`, `financial_title`, `stock_transfer`, `inventory_count`.
- Obtém o número dentro da mesma transação com lock pessimista: `DocumentSequence.find("key", key).withLock(LockModeType.PESSIMISTIC_WRITE).firstResult()`, incrementa e grava (o lock de linha evita duplicidade).
- Formato exibido: `prefix + zero-padding` (ex.: `OS-000123`). Coluna `number` guarda o inteiro; `code` guarda o formatado.
- Configurável por tenant em Configurações (prefixo e próximo número, nunca menor que o último usado).

## 11. Seed do tenant (no signup)

Criado na mesma transação do signup, depois de definir o tenant no `TenantContext`:

- Roles de sistema: `owner`, `admin`, `manager`, `seller`, `technician`, `stock_keeper`, `finance` com as permissões padrão (arquivo 04).
- Loja `Matriz` (`is_headquarters = true`) com os dados da empresa e depósito `Principal` (`is_default = true`).
- Unidades: `UN` (Unidade), `KG` (Quilograma, 3 casas), `G`, `L` (Litro, 3 casas), `ML`, `M` (Metro, 2 casas), `M2`, `CX` (Caixa), `PC` (Peça), `PAR`, `HR` (Hora — serviços).
- Conta financeira `Caixa da loja` (tipo `cash`).
- Formas de pagamento: Dinheiro, PIX, Cartão de débito, Cartão de crédito, Boleto, Transferência, Crediário (prazo).
- Condições de pagamento: À vista; 30 dias; 30/60; 30/60/90.
- Plano de contas padrão (receitas: Vendas de mercadorias, Prestação de serviços, Outras receitas; despesas: Compras de mercadorias, Fornecedores, Salários, Pró-labore, Aluguel, Energia, Água, Internet/Telefone, Impostos (DAS), Tarifas bancárias, Taxas de cartão, Marketing, Manutenção, Outras despesas).
- Sequências de documentos com `next_value = 1` e prefixos: `PV-` (pedido de venda), `ORC-`, `PC-`, `REC-`, `OS-`, `TIT-`, `TRF-`, `INV-`.
- Configurações (`companies.settings`): `{ "allowNegativeStock": false, "requireCashSession": true, "maxDiscountPercentWithoutApproval": "10", "defaultWarrantyDays": 90, "quoteValidityDays": 15 }`.

## 12. Tarefas em segundo plano

`quarkus-scheduler` com `@Scheduled(..., concurrentExecution = SKIP)`. Com várias réplicas, cada execução pega `pg_try_advisory_xact_lock(<id do job>)` e sai se não conseguir. Jobs por tenant definem o tenant no `TenantContext` a cada empresa. `JOBS_ENABLED=false` desliga todos (testes).

| Job | Frequência | Ação |
|-----|-----------|------|
| `expire_tokens` | 1 h | apaga refresh/reset/convites expirados há mais de 7 dias |
| `mark_overdue_installments` | diário 03:00 BRT | marca parcelas vencidas (`status = overdue`) |
| `expire_quotes` | diário | orçamentos vencidos → `expired` |
| `orphan_files` | diário | §9.5 |
| `send_mail_retry` | 1 min | reenvia e-mails com falha (tabela `email_outbox`) |

E-mails são gravados em `email_outbox` na transação de negócio e enviados pelo worker (job em virtual thread) com o `Mailer` bloqueante do `quarkus-mailer` (garante envio mesmo se o SMTP falhar no momento).

## 13. Observabilidade

- Logs estruturados (`quarkus-logging-json` em produção) com `requestId`, `tenantId`, `userId`, rota, status e latência (MDC preenchido pelos filtros).
- `GET /health/live` e `GET /health/ready` (SmallRye Health; o ready checa banco e storage).
- `/metrics` (Micrometer + Prometheus), exposto só na rede interna.

## 14. Testes da API

- **Unitários** (JUnit 5): validadores (CPF/CNPJ alfanumérico/CEP), cálculo de custo médio, totais de documentos, máquinas de estado, política de senha.
- **Integração** (`@QuarkusTest` + RestAssured, Dev Services com PostgreSQL 18, `MemoryStorage`, mailer mock): cada recurso testa CRUD, paginação, busca, exclusão, lixeira, restauração (inclusive conflito), revisões, isolamento entre tenants (criar dados no tenant A e garantir 404 no tenant B, também em `trash` e `revisions`), permissões (403) e concorrência (409 de versão).
- **Ponta a ponta:** jornada completa (signup → signin → produtos → compra → venda → conferência do estoque), concorrência, isolamento, convite e recuperação de senha, especificados com valores esperados em [09-testes-automatizados-api.md](09-testes-automatizados-api.md). As mesmas classes rodam contra o **binário nativo** com `@QuarkusIntegrationTest`. Também: OS aberta → itens → concluída → faturada.
- **Virtual threads** (`quarkus-junit5-virtual-threads`): `VirtualThreadsTest` confere que os resources rodam em virtual thread (`Thread.currentThread().isVirtual()` num endpoint de diagnóstico do perfil de teste) e usa `@ShouldNotPin` nos fluxos principais (signin, criação de produto, venda PDV, geração de PDF) para falhar se houver pinning. Um teste ArchUnit barra `Uni`, `Multi`, `@NonBlocking` e as extensões reativas.
- Cobertura mínima (JaCoCo): 80% nos services e em `common/`.

## 15. OpenAPI e Swagger UI

A API publica um contrato **OpenAPI 3.1** completo e a interface **Swagger UI** para explorar e testar os endpoints, **também em produção**. O contrato é a fonte dos tipos TypeScript de admin, web e mobile (`src/api/` de cada cliente).

### 15.1 Abordagem: gerado do código pelo SmallRye OpenAPI

- O contrato é **gerado a partir do código** (`quarkus-smallrye-openapi`), inclusive para os recursos do REST Data Panache. Nunca escrever o JSON/YAML à mão.
- Resources e DTOs usam as anotações MicroProfile OpenAPI (`@Tag`, `@Operation`, `@APIResponse`, `@Parameter`, `@Schema`, `@ExampleObject`). Nos recursos gerados, as anotações ficam nos métodos redeclarados na interface.
- `openapi/ErpOasFilter` (`OASFilter`) acrescenta: `x-permission` em cada operação (a partir das roles exigidas), as respostas de erro reutilizáveis, os headers padrão e o `info.description` lido de `openapi/description.md`.

```properties
mp.openapi.extensions.smallrye.openapi=3.1.0
quarkus.smallrye-openapi.path=/api/v1/openapi
quarkus.smallrye-openapi.info-title=ERP API
quarkus.smallrye-openapi.info-version=${quarkus.application.version}
quarkus.smallrye-openapi.servers=${APP_PUBLIC_URL}        # os paths já começam com /api/v1
quarkus.smallrye-openapi.security-scheme=jwt
quarkus.smallrye-openapi.security-scheme-name=bearerAuth
quarkus.smallrye-openapi.auto-add-security-requirement=true
quarkus.smallrye-openapi.operation-id-strategy=CLASS_METHOD
quarkus.smallrye-openapi.store-schema-directory=openapi        # exporta openapi.json/.yaml no build (§15.6)

quarkus.swagger-ui.always-include=true                          # inclui no build de produção (e no nativo)
quarkus.swagger-ui.path=/api/v1/docs
quarkus.swagger-ui.title=ERP API — Documentação
quarkus.swagger-ui.persist-authorization=true
quarkus.swagger-ui.try-it-out-enabled=true
```

### 15.2 Conteúdo obrigatório do contrato

**Documento:**

| Campo | Valor |
|-------|-------|
| `openapi` | `3.1.0` |
| `info.title` | `ERP API` |
| `info.version` | versão do `pom.xml` (ex.: `1.4.0`); a versão da rota (`v1`) fica no `servers.url` |
| `info.description` | Markdown em pt-BR com: como autenticar (signup/signin → `accessToken` → botão **Authorize** do Swagger UI), multi-tenant (o tenant vem do token), listagem/busca/paginação (§8.1), formato de dinheiro e quantidade como string (§5.2 do arquivo 01), erros problem+json (§8.2), rate limit (§8.3), concorrência otimista com `version` (§7.4), exclusão/lixeira/revisões (§7) |
| `info.contact`, `info.license` | dados do projeto |
| `servers` | `${APP_PUBLIC_URL}/api/v1` do ambiente atual |
| `tags` | uma por recurso, em pt-BR, com descrição (ex.: `Produtos`, `Vendas`, `Ordens de serviço`) |

**Segurança:**
- `components.securitySchemes.bearerAuth`: `type: http`, `scheme: bearer`, `bearerFormat: JWT`, com descrição de como obter o token.
- Operações com `@RolesAllowed` recebem o requisito `bearerAuth`. Rotas públicas (signup, signin, refresh, recover/reset password, convite, utilitários públicos) usam `@PermitAll` e declaram `security: []`.
- Cada operação autenticada tem a extensão `x-permission` com a permissão exigida (arquivo 04), e a descrição repete a permissão em texto.

**Operações** — todas devem ter:
- `operationId` único (`ProductResource_search`, `SalesOrderResource_complete`).
- `summary` curto e `description` em pt-BR, incluindo regras de negócio relevantes e efeitos colaterais (ex.: "concluir a venda baixa o estoque e gera os títulos financeiros").
- Parâmetros de path e query com tipo, formato e descrição. Listagens declaram `page`, `size`, `sort` (com os campos permitidos), `q` e os filtros da whitelist.
- Corpo da requisição com `example` realista (dados brasileiros fictícios: CNPJ válido, CEP, valores em reais).
- Respostas de sucesso com schema e exemplo, e as respostas de erro aplicáveis.
- Headers de resposta documentados: `Link` e `X-Total-Count` (listas), `Location` (201), `RateLimit-Limit`, `RateLimit-Remaining`, `RateLimit-Reset` (todas), `Retry-After` (429).
- Uploads com `multipart/form-data` (campo `file` como `string`/`binary` e campos extras).
- Relatórios (§17) documentam as três representações da resposta `200`: `application/json` (schema do relatório), `text/csv` e `application/pdf` (`string`/`binary`), e o parâmetro `format`.
- Rotas depreciadas com `deprecated: true` e a alternativa na descrição.

**Respostas reutilizáveis** (`components.responses`), todas `application/problem+json` com schema `Problem` e exemplo:
`BadRequest` (400), `Unauthorized` (401), `Forbidden` (403), `NotFound` (404), `Conflict` (409, com exemplos para `version_conflict`, `duplicate`, `cannot_delete`, `insufficient_stock`, `invalid_status_transition`), `UnprocessableEntity` (422, schema `ValidationProblem` com `errors`), `PayloadTooLarge` (413), `UnsupportedMediaType` (415), `TooManyRequests` (429, com headers `Retry-After` e `RateLimit-*`), `InternalError` (500).

**Schemas:**

| Tipo Java | Schema OpenAPI |
|-----------|----------------|
| `UUID` | `string`, `format: uuid` |
| `BigDecimal` (dinheiro) | `string`, `format: decimal`, `pattern: ^-?\d+\.\d{2}$`, exemplo `"1234.50"` |
| `BigDecimal` (quantidade/custo) | `string`, `format: decimal`, `pattern: ^-?\d+\.\d{4}$`, exemplo `"2.5000"` |
| CNPJ / CPF / CEP (`String` com `@ValidCnpj` etc.) | `string` com `pattern` e exemplo |
| `Instant` / `LocalDate` | `string`, `format: date-time` / `date` |
| enums (`SalesOrderStatus` etc.) | `string` com `enum` em snake_case e `x-enum-descriptions` com os rótulos pt-BR |
| `Problem`, `ValidationProblem` | RFC 9457 + `code`, `requestId`, `errors`, `scope`, `retryAfterSeconds` |

- Campos opcionais e anuláveis corretamente marcados (`@Schema(required = true)` só nos obrigatórios; `nullable` quando a API retorna `null`).
- Campos `READ_ONLY` (`id`, `createdAt`...) com `readOnly: true`; `tenantId` não aparece.
- Campos condicionados a permissão (`costPrice`, `averageCost`) documentados como opcionais, com a permissão na descrição.

### 15.3 Endpoints de documentação

| Rota | Conteúdo |
|------|----------|
| `GET /api/v1/openapi` | contrato em YAML (`?format=json` ou `Accept: application/json` para JSON) |
| `GET /api/v1/docs` | **Swagger UI** |

- As rotas são públicas (sem token) e entram na faixa `public` do rate limit (§8.3).

### 15.4 Swagger UI

- Servido pelo próprio Quarkus (assets embutidos no binário; não depende de CDN).
- **Testar pelo Swagger UI:** o desenvolvedor chama `POST /auth/signin` (ou `/auth/signup`) no próprio Swagger UI, copia o `accessToken` e cola em **Authorize** (`bearerAuth`). Com `persist-authorization`, o token sobrevive a recargas. Como a página é servida pela própria API (mesma origem), não depende de CORS.
- A descrição (§15.2) explica esse passo a passo no topo da página.

### 15.5 Ambientes

| Ambiente | `API_DOCS_ENABLED` | Acesso |
|----------|--------------------|--------|
| development | `true` | livre |
| staging | `true` | livre |
| production | `true` | livre; a descrição avisa em destaque que o "Try it out" usa a API real (não testar com dados reais de clientes) |

- Com `API_DOCS_ENABLED=false`, as duas rotas da §15.3 retornam `404` (`quarkus.smallrye-openapi.enable` e `quarkus.swagger-ui.enable` em runtime).
- Se for preciso fechar as docs de produção depois, basta uma política HTTP (`quarkus.http.auth.permission.docs.paths=/api/v1/docs/*,/api/v1/openapi*`) com basic auth, sem mudança de código.

### 15.6 Contrato versionado no repositório

- O build (`./mvnw package`) grava `backend/openapi/openapi.json` e `openapi.yaml` (`store-schema-directory`), sem subir servidor nem banco.
- Os arquivos são **commitados**. `npm run gen:api` em cada cliente gera `src/api/schema.d.ts` a partir de `backend/openapi/openapi.json`, com `openapi-typescript`; o cliente usa `openapi-fetch`.
- CI (job `api-test`):
  1. build e falha se `backend/openapi/` mudar (`git diff --exit-code`) — contrato desatualizado.
  2. Lint do contrato com `@redocly/cli lint` (regras: `operationId` único, toda operação com tag, summary, resposta 4xx e exemplo; sem schemas sem uso).
  3. `oasdiff breaking` contra o contrato da `main`: mudança incompatível dentro de `/api/v1` falha o PR (ver §3.1), salvo com o label `breaking-change-approved`.

### 15.7 Testes do contrato

- `OpenApiContractTest` (`@QuarkusTest`), sobre o contrato servido em `/api/v1/openapi?format=json`:
  - toda operação tem `operationId`, `tag`, `summary`, e declara `security` ou `security: []`;
  - toda operação autenticada tem `x-permission` existente no catálogo de permissões e documenta `401`, `403` e `429`;
  - toda operação com corpo documenta `422`; toda operação de item documenta `404`.
- Nos testes de ponta a ponta (arquivo 09), o RestAssured usa o `OpenApiValidationFilter` (`swagger-request-validator-restassured`) para **validar cada requisição e resposta** contra o contrato. Uma resposta fora do contrato faz o teste falhar.
- `GET /api/v1/docs` retorna `200` com `text/html` e `GET /api/v1/openapi?format=json` retorna um documento válido (`openapi = "3.1.0"`); com `API_DOCS_ENABLED=false`, ambos `404`.

## 16. Build nativo

A API **precisa compilar e rodar como executável nativo** (GraalVM/Mandrel para Java 25). A imagem de produção é a nativa.

- Build: `./mvnw package -Dnative -Dquarkus.native.container-build=true` (builder Mandrel em container; não exige GraalVM local). Imagem: `src/main/docker/Dockerfile.native-micro` sobre `quay.io/quarkus/quarkus-micro-image`.
- Regras para manter o build nativo:
  - Só extensões Quarkus/Quarkiverse ou bibliotecas puras Java sem JNI. Nada de bibliotecas com binário nativo (ex.: encoders WebP, Argon2 via JNA).
  - Classes serializadas pelo Jackson fora dos resources (payload do outbox, `settings`, projeções usadas só em código) têm `@RegisterForReflection`.
  - Recursos lidos em runtime entram no binário: `quarkus.native.resources.includes=templates/**,db/changelog/**,openapi/**,fonts/**`. Os relatórios são compilados no build (`.jasper`) pela extensão `quarkus-jasperreports`; nada de compilar `.jrxml` em runtime.
  - JasperReports: só fontes embutidas (nunca fontes do sistema, que não existem na imagem micro), `net.sf.jasperreports.awt.ignore.missing.font=false` e expressões em Java simples nos templates (sem Groovy/scripts).
  - BouncyCastle registrado como provider (`quarkus.security.security-providers=BC`); ImageIO via `quarkus-awt`.
  - Sem geração de classes ou proxies em runtime; inicialização estática pesada com `@Startup` em vez de blocos `static`.
- CI: o job `api-native` gera o binário e roda `./mvnw verify -Dnative` (as jornadas `@QuarkusIntegrationTest` contra o executável; arquivo 09 §8). O PR falha se o build nativo ou esses testes falharem.
- Metas: inicialização < 0,2 s e memória RSS em repouso < 100 MB.

## 17. Relatórios em PDF (JasperReports)

Os relatórios do arquivo 04 §12.2 são emitidos pela API em JSON, CSV ou **PDF**. O PDF é gerado com **JasperReports** (extensão `quarkus-jasperreports`) e baixado diretamente da API; os clientes não montam esses PDFs.

### 17.1 Fluxo

```
GET /reports/abc-curve?dateFrom=2026-07-01&dateTo=2026-09-30&criterion=revenue&format=pdf
  → ReportResource valida parâmetros e permissão
  → AbcCurveReport.query(params)       # consulta com o tenant do token → List<Map<String, Object>> + totais
  → format=json → JSON | format=csv → CSV | format=pdf → ReportRenderer.pdf("abc-curve", rows, params)
```

- Cada relatório é uma classe `Report` em `modules/reports/` com: `id`, título, permissão, parâmetros (que alimentam o catálogo `GET /reports` e o OpenAPI), `query(params)` e o template.
- **A consulta é a mesma para os três formatos**: o PDF mostra exatamente as linhas e os totais do JSON.
- **O JasperReports nunca recebe conexão JDBC.** Os dados entram como `JRMapCollectionDataSource` (lista de mapas, sem reflexão), produzidos por consultas Panache/HQL (filtradas pelo `@TenantId`) ou por SQL nativo do pacote `modules/reports/` com `WHERE tenant_id = :tenant` explícito (§2). Assim, nenhum template consegue ler dados de outro tenant.
- Valores calculados (totais, % da curva ABC, classes) são calculados no Java e passados prontos; o template só formata e soma por grupo.

### 17.2 Templates

```
src/main/jasperreports/
├── _styles.jrtx              # estilos comuns: fonte, tamanhos, cores, zebra das linhas
├── _header.jrxml             # subrelatório: logo, nome fantasia, CNPJ formatado, título, filtros aplicados
├── _footer.jrxml             # subrelatório: "Emitido em 20/10/2026 14:32 por Maria Souza" · "Página 1 de 3"
├── price-list.jrxml
├── stock-position.jrxml
├── abc-curve.jrxml
└── ...                       # um .jrxml por relatório, com o mesmo nome do id
```

- Editados no Jaspersoft Studio e versionados como `.jrxml`; compilados no build (`.jasper`). Um template que não compila quebra o build.
- **Parâmetros comuns** passados a todo relatório: `COMPANY_NAME`, `COMPANY_CNPJ` (formatado), `COMPANY_LOGO` (bytes do logo, lidos do storage; ausente → só o nome), `REPORT_TITLE`, `FILTERS_TEXT` (filtros em texto, ex.: "Período: 01/07/2026 a 30/09/2026 · Critério: faturamento"), `GENERATED_AT` (no fuso da empresa), `GENERATED_BY`, `REPORT_LOCALE = pt_BR`, `REPORT_TIME_ZONE` = `companies.timezone`.
- **Formatação pt-BR:** moeda `R$ #.##0,00`, quantidade com as casas da unidade, datas `dd/MM/yyyy`, documentos com máscara. Números alinhados à direita.
- Orientação por relatório (retrato ou paisagem, coluna "PDF" da tabela do arquivo 04 §12.2), papel A4, margens de 1,5 cm, cabeçalho de colunas repetido em cada página, totais de grupo e total geral no fim.
- **Fontes embutidas** (`src/main/resources/fonts/`, família DejaVu Sans ou Inter, regular e negrito) registradas pela extensão de fontes do JasperReports e marcadas como `pdfEmbedded`, para acentuação correta em qualquer leitor e no binário nativo.
- Metadados do PDF: título, autor (nome fantasia), criador `ERP`; PDF/A não é exigido na v1.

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
- Geração na virtual thread da requisição (§3.2), com no máximo `REPORT_MAX_CONCURRENT` renderizações simultâneas por instância (semáforo; excedente espera até `REPORT_TIMEOUT_SECONDS` e então responde `503` com `Retry-After`). As rotas `/reports/*` estão na faixa `heavy` do rate limit (§8.3.3).
- Métricas: `report_generation_seconds{report,format}` e `report_rows{report}`; log `INFO` com relatório, formato, linhas, tempo, tenant e usuário.

### 17.4 Testes

- `ReportTemplatesTest`: todo relatório do catálogo gera PDF com dados de exemplo e com lista vazia (sem exceção, `%PDF` no início).
- Na jornada (arquivo 09 §4, passo 8), o PDF de `stock-valuation` e de `abc-curve` é baixado e o texto, extraído com PDFBox, contém os valores esperados — **também no binário nativo**, que é onde fontes e reflexão costumam falhar.
- Teste de isolamento: relatório emitido pelo tenant B não contém dados do tenant A.

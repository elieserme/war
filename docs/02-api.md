# 02 — API (Quarkus + Java 25)

## 1. Dependências (`api/pom.xml`)

Projeto Maven (`./mvnw`), Java 25, Quarkus na versão estável mais recente com suporte a Java 25. Toda extensão abaixo precisa funcionar em **modo nativo** (§16). O código é **imperativo, executado em virtual threads** (§3.2): não usar as extensões e APIs reativas do Quarkus.

| Extensão / biblioteca | Uso |
|-----------------------|-----|
| `quarkus-rest`, `quarkus-rest-jackson` | Endpoints JAX-RS e JSON |
| `quarkus-hibernate-orm-panache` | Entidades **Panache active record** |
| `quarkus-hibernate-envers` | Revisões (auditoria com usuário) e registros excluídos (lixeira/restauração, §7) |
| `quarkus-hibernate-validator` | Validação das entidades e DTOs (Bean Validation) |
| `quarkus-jdbc-postgresql` | Driver PostgreSQL 18 |
| `quarkus-flyway`, `flyway-database-postgresql` | Migrações (`db/migration` para o `public`, `db/tenant` para cada empresa), rodadas pelo `CustomTenantSchemas` (§6) |
| `quarkus-smallrye-jwt`, `quarkus-smallrye-jwt-build` | Validação e emissão do access token JWT |
| `quarkus-smallrye-openapi` | Contrato OpenAPI e Scalar UI (§15) |
| `quarkus-amazon-s3` (Quarkiverse) + `url-connection-client` | Storage S3 compatível (§9) |
| `quarkus-mailer` | E-mail; os textos pt-BR ficam em `MailTemplates` (Java), sem Qute |
| `quarkus-rest-client-jackson` | Clientes síncronos da BrasilAPI (CEP, CNPJ, bancos), do ViaCEP (CEP, quando a BrasilAPI falha) e da API de localidades do IBGE (municípios), para `/utils/*` (arquivo 04 §13), com cache do `quarkus-cache` |
| `quarkus-cache` | Cache em memória (Caffeine): permissões da membership (`CustomAccess`, 60 s); CEP/CNPJ quando existirem |
| `org.hibernate.orm:hibernate-jcache` | Declarada no `pom.xml`; o cache de segundo nível das entidades com `@Cache` é o do Quarkus (§7.5) |
| `com.github.f4b6a3:uuid-creator` | UUID v7 dos ids (`UuidCreator.getTimeOrderedEpoch()`), compatível com o build nativo (§7.1) |
| `quarkus-scheduler` | Tarefas periódicas (§12) |
| `quarkus-smallrye-health` | Health checks em `/q/health/*` (§13) |
| `quarkus-micrometer-registry-prometheus`, `quarkus-logging-json` | **Previstas**, ainda não estão no `pom.xml`: métricas e logs estruturados (§13) |
| `quarkus-awt` | Processamento de imagem (ImageIO) no binário nativo |
| `quarkus-jasperreports` (Quarkiverse, 1.4.3, JasperReports 7.1) | Relatórios em PDF: compila os `.jrxml` de `src/main/jasperreports` em `.jasper` no build e registra o JasperReports para o binário nativo (§17). O `zstd-jni` que ela traz (pelo POI) é fixado em `1.5.7-17` no `dependencyManagement`: a partir da 1.5.7-18 ele usa FFM no Java 22+, que o `native-image` não aceita |
| `org.apache.pdfbox:pdfbox` (teste) | Texto dos PDFs gerados, nos testes de relatório (§17.4) |
| `org.bouncycastle:bcprov-jdk18on` | Argon2id para senhas |
| `com.twelvemonkeys.imageio:imageio-webp`, `com.drewnoakes:metadata-extractor` | Leitura de WebP e orientação EXIF |
| Teste: `quarkus-junit`, `rest-assured`, `quarkus-jacoco`, `archunit-junit5` | Testes (§14 e arquivo 09). Previstos: `quarkus-junit5-virtual-threads`, `quarkus-test-security-jwt`, `swagger-request-validator-restassured`, `assertj` |

## 2. Estrutura do projeto

O código fica no pacote `net.decisao`, com uma pasta por assunto (não há `common/`, `tenancy/` nem `modules/`). A infraestrutura compartilhada fica em `custom/`, com o prefixo `Custom` nas classes. Os resources se chamam `<Nome>ResourceV1`, e a versão também vai no `@Path` (`/v1/...`, §3.1).

```
api/
├── pom.xml
├── mvnw, mvnw.cmd, .mvn/
├── mise.toml                      # versões de GraalVM, Java e Quarkus CLI (o Maven vem do wrapper)
├── dev/jwt/                       # par de chaves RS256 só de dev e teste (fora do classpath; produção usa secrets, §4)
├── docker-compose.yml             # produção: HAProxy (lb), api01 e api02, PostgreSQL 18, dba e autoheal (arquivo 01 §6)
└── src/
    ├── main/
    │   ├── docker/                # Dockerfile.native (produção, usado pelo CI), Dockerfile.native-micro,
    │   │                          # Dockerfile.jvm, Dockerfile.legacy-jar, haproxy.cfg, certs.d/
    │   ├── jasperreports/         # templates dos relatórios (.jrxml, .jrtx), compilados no build (§17.2)
    │   ├── resources/
    │   │   ├── application.properties
    │   │   ├── db/migration/      # migrations Flyway do schema public (arquivo 03)
    │   │   ├── db/tenant/         # migrations Flyway de cada schema de empresa (arquivo 03)
    │   │   ├── ssl/               # certificado do HTTPS
    │   │   └── META-INF/resources/docs/index.html   # referência da API com Scalar (§15)
    │   └── java/net/decisao/
    │       ├── custom/            # base de todos os módulos:
    │       │                      #   CustomBaseModel, CustomBaseResource (CRUD, lixeira, revisões, §8.1)
    │       │                      #   CustomAuditListener, CustomAuditable, CustomRevisionEntity(+Listener), CustomHistory (§7)
    │       │                      #   CustomTenantResolver, CustomTenantContext, CustomTenantSchemas, CustomPublicSchemaGuard,
    │       │                      #   CustomMigrationPending (§6)
    │       │                      #   CustomPermissionAugmentor, CustomPermissions, CustomAccess (§5)
    │       │                      #   CustomProblem, CustomProblemMapper, CustomConstraintViolationMapper (§8.2), CustomPages
    │       ├── auth/              # AuthResourceV1, AuthService, AuthViews, CompanyResourceV1 (/v1/companies/current),
    │       │                      # entidades globais (User, Company, UserCompany, Permission, RefreshToken,
    │       │                      # PasswordResetToken, Invitation), Cnpj, PasswordHasher, OpaqueTokens
    │       ├── user/              # membros, convites, perfis e permissões: UserResourceV1, InvitationResourceV1,
    │       │                      # RoleResourceV1, PermissionResourceV1, Membership, Role, MembershipService
    │       ├── storage/           # Storage, S3Storage, MemoryStorage, StorageProducer, Images, ImageProcessor (§9)
    │       ├── mail/              # EmailOutbox, MailTemplates (textos pt-BR em Java), MailWorker (envio e limpeza, §12)
    │       ├── color/             # Color, ColorResourceV1 (cadastro de exemplo)
    │       ├── brand/             # Brand, Model, BrandResourceV1
    │       ├── store/             # Store, StoreResourceV1
    │       ├── util/              # /v1/utils (CEP, CNPJ) e /v1/enums (CustomEnums)
    │       ├── partner/, unit/, category/, product/, payment/   # cadastros da F4
    │       ├── stock/, purchase/  # estoque, transferências, inventário e compras (F5)
    │       ├── sales/, finance/   # vendas, caixa (Charges, Sales) e financeiro (Finance) da F6
    │       ├── service/           # ordens de serviço (F7)
    │       ├── report/            # Report e um *Report por relatório, Reports (catálogo), ReportResourceV1,
    │       │                      # ReportRenderer (PDF), ReportCsv (§17)
    │       └── dashboard/         # DashboardResourceV1 (04 §12.1)
    └── test/java/net/decisao/
        ├── support/Api.java       # signup, signin, convites, CNPJ (numérico e alfanumérico) e UUID v7 de teste,
        │                          # tokens lidos do email_outbox (DataSource na JVM, JDBC do Dev Services nos *IT)
        ├── ArchitectureTest.java  # ArchUnit (§3.2)
        ├── auth/AuthTest.java, auth/AuthIT.java
        ├── user/MembershipTest.java, user/MembershipIT.java
        ├── catalog/CatalogTest.java, catalog/CatalogIT.java
        ├── catalog/RegistersTest.java, stock/, purchase/, finance/, sales/, service/   # um *Test e um *IT por módulo
        ├── report/ReportTest.java, report/ReportIT.java     # relatórios e dashboard, PDF lido com PDFBox
        ├── report/ReportTemplatesTest.java                  # só na JVM: todo template renderiza (§17.4)
        ├── custom/ProblemTest.java, custom/ProblemIT.java   # problem+json e request id
        └── mail/MailWorkerTest.java                        # só na JVM: chama os jobs direto
```

Ainda não há pasta para os anexos (§9.4). Cada módulo novo entra como `net/decisao/<assunto>/`.

Cada módulo segue um de dois padrões:

**Cadastro** (CRUD do `CustomBaseResource`, §8.1), como em `color/`, `brand/` e `store/`:

```
product/
├── Product.java              # @Entity @Audited, extends CustomBaseModel (active record: Product.find(...), product.persist())
├── ProductResourceV1.java    # @Path("/v1/products"), extends CustomBaseResource<Product> (CRUD, trash, restore, revisions)
└── ProductService.java       # regras que não cabem na entidade (bloqueio de exclusão, imagem)
```

**Documento com fluxo** (vendas, compras, OS, títulos, transferências, inventários):

```
sale/
├── SalesOrder.java, SalesOrderItem.java, SalesOrderPayment.java   # entidades active record
├── SalesOrderResourceV1.java # classe JAX-RS (@Path("/v1/sales-orders")) com CRUD e ações (complete, cancel, ...)
├── SalesOrderService.java    # regras, máquina de estados, estoque e financeiro na mesma transação
└── dto/                      # records de entrada e saída das ações
```

Regras:
- Lógica de consulta fica na entidade (métodos estáticos do active record: `Product.findBySku(sku)`). Regras que envolvem várias entidades ficam no service, com `@Transactional`.
- O isolamento entre empresas vem do schema da sessão (§6), não de filtros nas consultas: HQL, Criteria, Panache, SQL nativo e o `AuditReader` leem e gravam no schema da empresa do token. Nunca qualificar tabelas de negócio com o nome de um schema; só as tabelas globais são lidas com `public.` explícito quando preciso.
- Resources não contêm regra de negócio; delegam para a entidade ou o service.

## 3. Configuração HTTP: CORS, compressão e filtros

Trecho de `application.properties`:

```properties
# Sem quarkus.rest.path: cada resource declara o prefixo da versão no @Path (/v1/auth, /v1/users, ...).
# Rotas do Quarkus (health, OpenAPI, Swagger UI) ficam em /q/*; a Scalar UI, em /docs/.

# CORS: desligado até QUARKUS_HTTP_CORS_ENABLED=true; as origens são o admin e o front web
quarkus.http.cors.origins=${ADMIN_URL:http://localhost:5173},${WEB_URL:http://localhost:5174}
quarkus.http.cors.exposed-headers=Link,X-Total-Count,X-Request-Id,Content-Disposition,Retry-After

# Compressão das respostas JSON (gzip/deflate conforme Accept-Encoding) e descompressão de requisições
quarkus.http.enable-compression=true
quarkus.http.enable-decompression=true
quarkus.http.compress-media-types=application/json,application/problem+json,text/csv,text/html,application/yaml   # PDF não: já é comprimido

# Corpo máximo: acima de MAX_UPLOAD_BYTES (10 MB) mais o overhead do multipart, para o Images responder o 413
quarkus.http.limits.max-body-size=11M
```

- **CORS:** o filtro de CORS do Quarkus **não está ligado** (`quarkus.http.cors.enabled` não é definido), então a API não responde headers `Access-Control-*` e as propriedades `origins` e `exposed-headers` acima não têm efeito. Por isso um cliente de navegador só chama a API pela mesma origem: o admin em dev usa o proxy do Vite (`/api/*` → `http://localhost:8080`, `admin/vite.config.ts`). Um front publicado em outro domínio não consegue chamar a API até o CORS ser ligado, com as origens de produção. Quando for ligado (`QUARKUS_HTTP_CORS_ENABLED=true`), valem as origens `ADMIN_URL` e `WEB_URL` e os headers expostos `Link`, `X-Total-Count`, `X-Request-Id`, `Content-Disposition` (nome do arquivo dos relatórios) e `Retry-After`. O mobile não depende de CORS.
- **CORS em produção:** o `docker-compose.yml` repassa `QUARKUS_HTTP_CORS_ENABLED` e `QUARKUS_HTTP_CORS_ORIGINS` às duas instâncias (vazias no arquivo; valem as do ambiente do servidor). O admin publicado no Cloudflare Pages chama a API direto (`VITE_API_URL`), então em produção essas variáveis precisam ligar o CORS e listar a origem do admin (e a do front web); `QUARKUS_HTTP_CORS_ORIGINS` substitui `ADMIN_URL`/`WEB_URL`.
- **Compressão:** a resposta JSON é comprimida quando o cliente envia `Accept-Encoding: gzip` (ou `deflate`). Imagens e PDFs não estão em `compress-media-types` e não são recomprimidos. Os clientes enviam `Accept-Encoding: gzip`.
- **Limite do corpo:** o único limite é o `max-body-size` de 11 MB, igual para JSON e upload. Não há limite próprio de 2 MB para JSON. O upload acima de `MAX_UPLOAD_BYTES` responde `413 payload_too_large` em problem+json (§9); um corpo acima de 11 MB é recusado pelo Quarkus, sem corpo problem+json.
- **Filtros:** o único filtro próprio é o do request id (abaixo), na camada HTTP. A requisição passa pela autenticação JWT (não proativa: `quarkus.http.auth.proactive=false`, o token é validado quando o resource exige), pelo `CustomPermissionAugmentor` (§5) e pelo `CustomTenantResolver` (§6) antes do resource.
- **Proxy reverso:** o encaminhamento de proxy do Quarkus (`quarkus.http.proxy.*`) **não está ligado**. A API ignora `X-Forwarded-For` e `Forwarded` e vê o IP do HAProxy. Não há `TRUSTED_PROXIES`: o rate limit, que precisaria do IP real do cliente, fica na CDN (§8.3).
- **Request id** (`CustomRequestId`, uma rota do Vert.x antes do Quarkus REST): usa o `X-Request-Id` do cliente quando é um token seguro (`[A-Za-z0-9._-]{1,64}`); senão gera um UUID. Toda resposta leva o `X-Request-Id`, inclusive as de rota inexistente e de falha de autenticação, e todo problem+json leva o mesmo valor em `requestId` (§8.2). O id ainda não vai para o MDC dos logs (§13).
- **Versão:** a resposta não leva `X-API-Version`; a versão está só no caminho (`/v1`).
- **Timeouts:** valem os padrões do Quarkus (`quarkus.http.idle-timeout` de 30 min, transação de 60 s). Não há timeout de 30 s por requisição.

### 3.1 Versionamento

- Prefixo `/v1`, declarado no `@Path` de cada resource (`@Path("/v1/auth")`, `@Path("/v1/users")`, `@Path("/v1/colors")`...); não há `quarkus.rest.path`. Mudanças incompatíveis geram resources em `/v2`; a v1 é mantida por no mínimo 6 meses após o lançamento da v2.
- Mudanças compatíveis (novo campo opcional, novo endpoint) entram na v1.
- Não há header `X-API-Version`: a versão é a do caminho.
- O contrato OpenAPI fica em `/q/openapi`, a Scalar UI em `/docs/` (dev e produção) e o Swagger UI em `/q/swagger-ui` (só dev; caminhos padrão do Quarkus). Detalhes em §15.

### 3.2 Modelo de execução: virtual threads, sem programação reativa

A API usa o modelo **imperativo (bloqueante) sobre virtual threads** do Java 25. **Não** usa o modelo reativo do Quarkus.

- **Endpoints:** todo resource JAX-RS é anotado com `@RunOnVirtualThread` (na classe). Cada requisição roda em uma virtual thread própria, com código sequencial: JDBC, Hibernate, S3, SMTP e REST client bloqueiam a virtual thread, não a thread do sistema.
- **Cadastros:** o `CustomBaseResource` (§8.1) é escrito à mão, com `@RunOnVirtualThread` e `@Authenticated` na própria classe base, porque o Quarkus REST lê essas anotações na classe que declara cada método. Assim todos os endpoints, inclusive os herdados, rodam em virtual thread.
- **Permitido:** `quarkus-rest` e `quarkus-rest-client` são as extensões padrão do Quarkus 3. Internamente usam o núcleo Vert.x, mas aqui são usadas só com assinaturas síncronas (retorno de objetos comuns), o que é o modelo imperativo.
- **Proibido** (verificado por ArchUnit e pela revisão do `pom.xml`):
  - extensões `quarkus-hibernate-reactive*`, `quarkus-reactive-pg-client`, `quarkus-hibernate-reactive-panache*` e as APIs `ReactiveMailer` e `S3AsyncClient`;
  - tipos `Uni`, `Multi`, `CompletionStage`/`CompletableFuture` como retorno de resources ou services;
  - `@NonBlocking` em resources e código de negócio rodando no event loop do Vert.x.
- **Clientes bloqueantes:** `Mailer` (não `ReactiveMailer`), interfaces síncronas do REST client (CEP/CNPJ/IBGE), `S3Client` síncrono (não `S3AsyncClient`), JDBC/Agroal com Hibernate ORM.
- **O que continua no event loop:** só a camada HTTP do Quarkus (Vert.x), o CORS, a compressão e filtros sem I/O (hoje só o do request id; o rate limit fica na CDN, §8.3). Código que acessa banco ou rede fora de um resource roda em virtual thread:
  - o `PermissionAugmentor` (que consulta membership e permissões) faz o trabalho em `AuthenticationRequestContext.runBlocking(...)`;
  - jobs agendados usam `@Scheduled` + `@RunOnVirtualThread`;
  - o worker do outbox de e-mail e o processamento após commit também rodam em virtual threads.
- **Concorrência limitada pelos recursos, não pelas threads:** virtual threads são baratas, então o limite real é o pool de conexões (`DATABASE_MAX_CONNECTIONS`, padrão 20). Requisições a mais esperam uma conexão; passado `DATABASE_ACQUISITION_TIMEOUT` (padrão 5 s), a resposta é `503 service_unavailable` com `Retry-After: 1`. Trabalho pesado de CPU (redimensionar imagem, gerar PDF) passa por semáforos (`IMAGE_MAX_CONCURRENT`, `REPORT_MAX_CONCURRENT`), para não ocupar todos os carriers.
- **Pinning:** no Java 25, `synchronized` não prende mais a virtual thread ao carrier (JEP 491). Ainda assim, evitar operações longas dentro de `synchronized` e código nativo (JNI), que continuam prendendo. Usar `ReentrantLock` em código novo que precise de exclusão mútua.
- **ThreadLocal:** o contexto da requisição vem do token, da `SecurityIdentity` e do CDI `@RequestScoped` (`CustomTenantContext`), que o Quarkus propaga para a virtual thread da requisição. Não criar `ThreadLocal` com cache por thread (cada requisição tem thread nova; o cache não seria reaproveitado). Se for preciso, usar `ScopedValue`.
- **Build nativo:** virtual threads funcionam no binário nativo (GraalVM/Mandrel 25); os testes da camada B (arquivo 09) cobrem isso.

## 4. Configuração (`.env.example`)

O Quarkus lê o `.env` em dev e as variáveis de ambiente em produção. O `application.properties` referencia estas variáveis (`${VAR}`); perfis `%dev`, `%test` e `%prod` ajustam o resto.

```dotenv
WEB_URL=http://localhost:5174               # links de e-mail (convite, reset)
ADMIN_URL=http://localhost:5173             # origem do CORS, com WEB_URL (§3)
MAX_JSON_BODY_BYTES=2097152               # previsto: hoje não há limite próprio para JSON (§3)
MAX_UPLOAD_BYTES=10485760

QUARKUS_DATASOURCE_JDBC_URL=jdbc:postgresql://localhost:5432/api
QUARKUS_DATASOURCE_USERNAME=api             # dono do database: migra e cria os schemas das empresas (§6)
QUARKUS_DATASOURCE_PASSWORD=api
DATABASE_MAX_CONNECTIONS=20

JWT_AUDIENCE=decisao-clients              # o issuer é fixo: https://decisao.net/issuer (mp.jwt.verify.issuer)
JWT_PRIVATE_KEY_LOCATION=file:/run/secrets/jwt-private.pem   # RS256; padrão. Em dev e teste: file:dev/jwt/privateKey.pem
JWT_PUBLIC_KEY_LOCATION=file:/run/secrets/jwt-public.pem     # as chaves nunca entram no jar nem no binário nativo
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


REPORT_MAX_ROWS=20000                       # acima disso: 422 report_too_large (§17)
REPORT_TIMEOUT_SECONDS=60
REPORT_MAX_CONCURRENT=4                     # gerações de PDF simultâneas por instância
IMAGE_MAX_CONCURRENT=4                      # processamentos de imagem simultâneos por instância
DATABASE_ACQUISITION_TIMEOUT=5S             # espera por conexão do pool antes de 503

JOBS_ENABLED=true
EXTERNAL_LOOKUPS_ENABLED=true              # false: /utils/* responde 503 lookups_disabled sem chamar ninguém
BRASILAPI_URL=https://brasilapi.com.br/api
VIACEP_URL=https://viacep.com.br
IBGE_URL=https://servicodados.ibge.gov.br
QUARKUS_LOG_LEVEL=INFO
QUARKUS_LOG_CONSOLE_JSON=false              # sem efeito até entrar o quarkus-logging-json (§13)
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

Não há um objeto de contexto com usuário, tenant, papéis e IP. Cada parte vem de um lugar:

- **Usuário, membership e empresa:** das claims do `JsonWebToken` injetado (`sub`, `mid`, `tid`).
- **Permissões:** o `CustomPermissionAugmentor` carrega o `Access` da membership pelo `CustomAccess` (perfis, permissões e lojas, em cache de 60 s) e coloca as permissões como papéis da `SecurityIdentity`. O resource testa com `CustomPermissions.require(identity, "colors.create")` (`403 forbidden` se faltar); o dono passa em todas.
- **Schema:** o `CustomTenantResolver` escolhe o schema da sessão pelo `tid` (§6). O `CustomTenantContext` (`@RequestScoped`) só guarda o schema forçado por `inCompany(companyId, work)`, usado nos fluxos sem token da empresa (§6.2).
- **Request id, IP e user agent:** não ficam em contexto. O request id está no header `X-Request-Id` da resposta (§3). O IP e o user agent são lidos da requisição pelo `AuthService` e gravados só no `refresh_token` (o IP também no `password_reset_token`).

- O tenant **nunca** é aceito de header, query ou body — vem somente do token (ou, nos fluxos públicos de auth, do service que acabou de resolver a membership; §6.2).
- Rotas sem token recebem `401` (`unauthorized`, `token_expired`, `token_invalid`) pelo `ExceptionMapper` de `AuthenticationFailedException`; sem permissão, `403 forbidden` com a permissão no `detail`.

### 5.4 Fluxos

**Signup** (`POST /auth/signup`, público; rate limit na CDN, §8.3):
1. Valida usuário (nome, e-mail, senha, aceite dos termos) e empresa (CNPJ válido, razão social, nome fantasia, regime tributário, telefone, endereço opcional).
2. Se o CNPJ já existe → `409 company_already_registered`. Se o e-mail já existe → `409 email_already_registered` (o usuário deve fazer login e pedir convite ou criar a empresa por `POST /companies` autenticado — v1.1).
3. Cria e migra o schema `tenant_<cnpj>` (`CustomTenantSchemas.migrate`); os perfis de sistema e suas permissões vêm da migration de `db/tenant`. Em `public`, grava `company` (o `id` é o CNPJ e passa a ser o tenant; `terms_version = '1'`, a versão atual dos termos), `custom_user` (com `terms_accepted_at`) e `user_company`. A membership do dono, com o perfil `owner`, é criada por `CustomTenantContext.inCompany`, em outra transação; se a parte de `public` falhar, ela é desfeita (§6.2). O **seed do tenant** (§11) vem das migrations de `db/tenant`; a loja Matriz, o depósito, as sequências e as configurações ainda são previstos.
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

### 6.1 Regra: um schema PostgreSQL por empresa

- `quarkus.hibernate-orm.multitenant=SCHEMA`. O tenant é o **id da empresa**: o CNPJ (ou CPF) sem máscara, até 14 caracteres alfanuméricos (`company.id`, já preparado para o CNPJ alfanumérico). O claim `tid` do token leva esse id.
- Cada empresa tem o schema `tenant_` + o id em minúsculas (ex.: `tenant_12abc34501de35`). `CustomTenantSchemas.schemaOf` valida o id antes de usá-lo como identificador SQL.
- As tabelas de negócio **não têm coluna `tenant_id`**: o isolamento vem do schema. O Quarkus troca o schema da conexão (`Connection.setSchema`) ao abrir a sessão do Hibernate, então vale para HQL, Criteria, Panache, SQL nativo e o `AuditReader`.
- O schema vem do `CustomTenantResolver`: o `tid` do token nas rotas autenticadas, e `public` nas requisições sem token e em `/v1/auth/*` e `/v1/companies/*` (que gravam `Company` e `User`, §6.2).
- **`public` guarda o que é global:** `company`, `custom_user` (e as `_rev` delas), o `rev` dessas revisões, `permission`, `user_company`, `refresh_token`, `password_reset_token`, `invitation` e `email_outbox`. Cada schema de empresa tem as tabelas de negócio, as `_rev` delas e um `rev` próprio (arquivo 03).
- `Company` e `User` são fixados em `public` (`@Table(schema)` e `@AuditTable(schema)`), então são lidos do mesmo jeito a partir de qualquer schema. São **gravados só a partir de `public`**, porque o Envers grava a revisão no `rev` do schema da sessão; o `CustomPublicSchemaGuard` recusa gravá-los a partir de outro schema.
- Chaves únicas de negócio são simples, sem tenant: `UNIQUE (sku)`.
- **Referências entre entidades** são serializadas como id (`"categoryId": "..."`). Como cada empresa só enxerga o próprio schema, um id de outra empresa simplesmente não existe: `422 invalid_reference`. O mesmo vale para ids recebidos em DTOs de ações.
- **Migrations:** o `migrate-at-start` do Quarkus fica desligado. Na inicialização, `CustomTenantSchemas` roda o Flyway em `public` (`db/migration`) e depois em cada empresa de `public.company` (`db/tenant`). A falha de uma empresa vai para o log e não impede a API de subir para as outras. Os jobs esperam as migrations terminarem (`CustomMigrationPending`).
- O usuário do banco precisa poder criar schemas (`CREATE` no database).
- Jobs que percorrem empresas (§12) abrem uma sessão no schema de cada uma.

### 6.2 Fluxos sem token

Signup, signin, aceite de convite, switch-tenant e reset de senha rodam em `public` e leem as tabelas globais. Para ler ou gravar dados de uma empresa (`membership`, `role`), o service usa `CustomTenantContext.inCompany`, que abre uma transação nova no schema da empresa (escolhida no signin, encontrada pelo convite ou recém-criada no signup). Como as duas transações são separadas, uma falha na parte de `public` desfaz o que foi criado no schema da empresa (compensação). As empresas de um usuário são listadas pelo índice global `public.user_company`, sem abrir cada schema.

- **Signup:** responde `409` se a empresa ou o e-mail já existem e cria o schema da empresa (Flyway) **antes** de gravar empresa e usuário. Se o Flyway falhar, nada é gravado e o signup pode ser repetido.

## 7. Modelo base, revisões (Envers), exclusão e concorrência

### 7.1 Campos padrão (todas as entidades de negócio)

| Coluna | Tipo | Regra |
|--------|------|-------|
| `id` | `UUID PRIMARY KEY` | UUID v7 gerado no `@PrePersist` quando vem nulo; um id informado precisa ser v7 (`400` se não for). Aceitar id já atribuído é o que permite restaurar com o mesmo id (§7.3) |
| `created_at` | `TIMESTAMPTZ` | `@CreationTimestamp` |
| `created_by` | `UUID` | `CustomAuditListener` (`@PrePersist`), do usuário do token |
| `updated_at` | `TIMESTAMPTZ` | `@UpdateTimestamp` |
| `updated_by` | `UUID` | `CustomAuditListener` (`@PreUpdate`) |

- **Sem coluna `version`:** não há concorrência otimista (§7.4).
- **Campos de auditoria fora do JSON:** `createdAt`, `createdBy`, `updatedAt` e `updatedBy` são `@JsonIgnore`. Eles não aparecem nas respostas e são ignorados no corpo das requisições; quem alterou o quê e quando é lido nas revisões (§7.2). O `PUT` preserva o `createdBy` de quem criou.
- **Validação:** o corpo do `POST` e do `PUT` passa por Bean Validation (`@Valid` no `CustomBaseResource`); falha → `422 validation_error` com o campo em `errors` (`name`, `models[0].name`). Hoje: `name` obrigatório e até 255 caracteres em `Color`, `Brand`, `Model` e `Store`; `rgb` opcional no formato `#rgb`, `#rrggbb` ou `#rrggbbaa`; `cnpj` da loja opcional, guardado sem pontuação e checado pelo `StoreResourceV1` (`CNPJ inválido.`).
- **Decimais como string** (`CustomJson`): todo `BigDecimal` sai como string decimal com a escala da coluna (`"12.5000"`, arquivo 01 §5); na entrada, string ou número.
- **Nomes em maiúsculas:** `Color`, `Brand`, `Model` (modelos da marca) e `Store` convertem `name` para maiúsculas no setter e no getter (`name.toUpperCase()`). O nome é gravado e devolvido em maiúsculas (`"red"` → `"RED"`). Por isso:
  - a chave única do nome (`color_uni_name`) não aceita a mesma palavra com outra caixa (`"Red"` e `"red"` dão `409`);
  - a ordenação por `name` é a da forma em maiúsculas;
  - os filtros já não diferenciam maiúsculas (§8.1), então `name=red` encontra `RED`;
  - os clientes mostram o nome como vem da API. Outros campos de texto (`rgb`, `cnpj` da loja) e as demais entidades (perfis, empresa, usuário) gravam o texto como recebido.

```java
@MappedSuperclass
@EntityListeners(CustomAuditListener.class)
public abstract class CustomBaseModel extends PanacheEntityBase implements CustomAuditable {
    @Id public UUID id;                    // UUID v7 gerado no @PrePersist se vier nulo; id informado precisa ser v7
    @JsonIgnore @CreationTimestamp public Instant createdAt;
    @JsonIgnore public UUID createdBy;
    @JsonIgnore @UpdateTimestamp public Instant updatedAt;
    @JsonIgnore public UUID updatedBy;
}
```

Não há colunas `deleted_at`/`deleted_by`: a exclusão é física e o Envers guarda o registro excluído (§7.3).

### 7.2 Revisões com Envers

Toda entidade de negócio é `@Audited`. Exceções: tabelas imutáveis, que já são o próprio histórico (`stock_movements`, `financial_transactions`, `service_order_status_history`), e derivadas (`stock_balances`, `document_sequences`). Configuração:

```properties
quarkus.hibernate-envers.store-data-at-delete=true              # o registro excluído fica completo na tabela _rev
quarkus.hibernate-envers.audit-table-suffix=_rev
quarkus.hibernate-envers.revision-field-name=rev_id
quarkus.hibernate-envers.revision-type-field-name=rev_type
```

- Estratégia de auditoria **padrão** do Envers (`DefaultAuditStrategy`): sem `ValidityAuditStrategy` (não há coluna `revend`), sem `global-with-modified-flag` (não há colunas `<campo>_mod`) e sem `track-entities-changed-in-revision` (não há tabela de entidades alteradas por revisão).

**Entidade de revisão** (tabela `rev`, DDL no arquivo 03 §12): uma revisão por transação, só com o número, o momento e o usuário.

```java
@Entity(name = "CustomRevisionEntity")
@Table(name = "rev", indexes = @Index(name = "idx_user_id", columnList = "userId"))
@RevisionEntity(CustomRevisionEntityListener.class)
public class CustomRevisionEntity {
    @Id @GeneratedValue(strategy = GenerationType.IDENTITY) @RevisionNumber
    public long id;                       // exigência do Envers: número sequencial (única chave não UUID do modelo)
    @RevisionTimestamp public long timestamp;   // epoch em milissegundos
    public UUID userId;                   // sub do token; null em escritas sem usuário
}
```

- `CustomRevisionEntityListener` grava o usuário do token. A revisão não guarda tenant, nome do usuário, request id nem IP.
- Campos sensíveis nunca entram nas revisões: `@NotAudited` em `password_hash`, `token_hash`, `mfa_secret`.
- As tabelas `<tabela>_rev` (com `rev_id`, `rev_type` e as colunas auditadas) são criadas pelas migrations Flyway, nunca pelo Hibernate.
- **Isolamento:** cada schema (o `public` e o de cada empresa) tem o próprio `rev` e as próprias `_rev`, e o `AuditReader` lê o schema da sessão. Não há filtro por tenant nas consultas de revisão; o isolamento vem do schema.

**Histórico de um registro** — `GET /{r}/{id}/revisions` (permissão `{p}.audit`), **mais antigo primeiro**, sem paginação; `404` se o id nunca existiu:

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

- `type` vem do `rev_type` (`ADD` → `create`, `MOD` → `update`, `DEL` → `delete`). Uma restauração aparece como `create` depois de um `delete`; quem exibe o histórico pode mostrá-la como "restaurado".
- `data` é o registro inteiro naquela revisão (no `delete`, o registro como foi excluído). A API não calcula os campos alterados: o cliente compara cada revisão com a anterior.
- `userId` é só o id; o nome vem de `GET /users` (membros da empresa), para quem tem `users.read`.
- Não há `?includeChildren` nem `GET /audit-logs`.

### 7.3 Exclusão, lixeira e restauração

- `DELETE /{r}/{id}` faz `entity.delete()` (DELETE físico). O Envers grava a revisão `DEL` com **todos os dados** (`store-data-at-delete`). Resposta `204`.
- **Regras de bloqueio** ficam no `beforeDelete` de cada resource e respondem `409` em problem+json (`code` `cannot_delete`, com o motivo no `detail`). Hoje só os perfis têm regra (perfis de sistema não podem ser excluídos). Regras previstas para os módulos de negócio:
  - produto com saldo de estoque diferente de zero ou em pedido aberto;
  - categoria com subcategorias ou produtos;
  - parceiro com títulos financeiros em aberto;
  - documentos já concluídos (venda concluída, recebimento confirmado, título pago) — esses devem ser **cancelados/estornados**, não excluídos;
  - loja com depósitos; depósito com saldo.
- Uma exclusão barrada por FK do banco responde **`409` sem corpo** (`CustomConstraintViolationMapper`, §8.2).
- Filhos (ex.: `sales_order_items`) são excluídos junto com o pai (`cascade = ALL`, `orphanRemoval = true`), na mesma transação e, portanto, na **mesma revisão**.
- **Lixeira:** `GET /{r}/trash` (permissão `{p}.trash`) lista os registros cuja última revisão é `DEL` (a revisão máxima de cada id, com `rev_type = DEL`), do schema da empresa, da exclusão mais recente para a mais antiga. Cada item tem o mesmo formato do histórico (§7.2): `revision`, `timestamp` (momento da exclusão), `userId` (quem excluiu), `type: "delete"` e `data` (o registro como foi excluído). Paginação como nas listas (`page`, `size`, `X-Total-Count`, `Link`).
- **Restaurar:** `POST /{r}/{id}/restore` (permissão `{p}.trash`) recria a entidade **com o mesmo id** a partir do snapshot da revisão `DEL`, junto com os filhos excluídos na mesma revisão. O Envers grava uma revisão `ADD`, que o histórico devolve como `create` (§7.2). Se o registro já existe (não foi excluído ou já foi restaurado) → **`409` sem corpo**. Se violar unicidade (ex.: outro produto com o mesmo SKU) ou uma referência obrigatória não existir mais → **`409` sem corpo** (violação de constraint, §8.2). Na restauração de um membro (`POST /users/{id}/restore`), as respostas de conflito saem em problem+json: o vínculo que não foi excluído (ou já foi restaurado) responde `409 conflict` ("O registro já existe."), e o usuário que já voltou à empresa por outro vínculo responde `409 restore_conflict`.
- O histórico e a lixeira são genéricos (`CustomHistory`, recebe a classe da entidade); o `CustomBaseResource` expõe `trash` e `restore` em todo cadastro.
- Arquivos no S3 de registros excluídos **são mantidos** até a limpeza (§9.5), para a restauração recuperar as imagens.
- **Exclusão definitiva das revisões** não é exposta na v1 (somente job de retenção configurável, desligado por padrão).

### 7.4 Concorrência

- **Não há concorrência otimista:** as entidades não têm `@Version`, as respostas não trazem `version` e o `PUT` não a recebe. Duas edições simultâneas do mesmo registro valem na ordem em que chegam: a última sobrescreve a anterior.
- O que mudou e quem mudou fica no histórico (§7.2).

### 7.5 Cache de segundo nível

- `Company`, `Color`, `Brand` e `Store` têm `@Cache(usage = READ_WRITE)`: o Hibernate guarda essas entidades, lidas por id, no cache de segundo nível do Hibernate ORM do Quarkus (Caffeine), em memória **de cada instância**. Nenhuma região é configurada no `application.properties`; valem os padrões do Quarkus.
- A chave do cache inclui o tenant (o schema da sessão), então uma empresa não lê o registro de outra pelo cache.
- **Várias réplicas:** o cache não é distribuído. Uma alteração feita em `api01` não invalida o cache de `api02`, que pode responder o valor antigo de um `GET /{r}/{id}` até a entrada sair do cache. Listas, filtros e contagens (consultas) não usam esse cache.
- As demais entidades (`User`, `Role`, `Membership`, `Model`...) não são cacheadas.

## 8. Convenções de requisição e resposta

### 8.1 Endpoints CRUD (`CustomBaseResource`) e listagem

Cada cadastro é um resource que estende o `CustomBaseResource`, escrito à mão (no lugar do REST Data Panache, DECISIONS.md). O resource define só o `@Path` e o prefixo das permissões:

```java
@Path("/v1/colors")
@Tag(name = "Color (v1)", description = "Color endpoints")
public class ColorResourceV1 extends CustomBaseResource<Color> {
    public ColorResourceV1() {
        super(Color.class, "colors");          // permissões colors.read, colors.create, ...
    }
}
```

Ganchos opcionais: `validate(entity, existing)` (regras antes de gravar), `beforeDelete(entity)` (bloqueios, §7.3), `afterWrite()` (depois do commit), `trashPermission()` (para módulos sem `.trash` no catálogo: os perfis usam `roles.delete` na lixeira e na restauração, e os membros, que não usam o `CustomBaseResource`, usam `users.delete`), `searchFields()` (campos de texto do `q`), `extraParams()`/`extraPredicates(...)` (filtros próprios, como o `categoryId` com subcategorias de `/products`) e `present(entity)` (esconde campos na resposta, como o custo do produto; recebe o registro já desligado da sessão, com as coleções carregadas).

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

Campos booleanos, UUID, numéricos e de data (`LocalDate`, `Instant`) aceitam `eq`, `ne`, `in`, `null` e `nnull`; numéricos e datas também `gt`, `gte`, `lt` e `lte` (`salePrice:gte=10`, `isSupplier=true`, `parentId=0192...`). Um valor que não converte para o tipo do campo → `400`.

**Busca `q`:** nos resources que definem `searchFields()`, `?q=texto` procura o texto (contém, sem diferenciar maiúsculas) em qualquer desses campos, combinado com os demais filtros. Ainda sem `unaccent` nem índice trigram (03 §1, **previsto**): hoje a busca diferencia acentos.

- **Não há `/search`, `ids` nem `/export`:** as telas de listagem usam o próprio `GET /{r}` com filtros, `q` e `X-Total-Count`.
- **Não há `PATCH`** e não há envelope: item é o objeto, lista é o array.
- Campo de `sort` ou de filtro inexistente (ou, no filtro, uma coleção/array) e operador inválido → `400`.
- O JSON da entidade é o contrato: campos de auditoria são `@JsonIgnore` (§7.1); referências são ids (`categoryId`); campos mantidos pela API são somente leitura (`@JsonProperty(access = READ_ONLY)`: `averageCost`, `currentBalance`, `isSystem`), e caminhos de imagem são `@JsonIgnore`, expostos como `imageUrl`/`imageThumbUrl`. Campos condicionados a permissão (`costPrice`, `averageCost`) voltam `null` para quem não tem `products.view_cost` (gancho `present`), e no `PUT` dessa pessoa o custo gravado é mantido.
- As escritas rodam numa transação própria e fazem `flush` dentro do método, para uma violação de constraint responder `409` (§8.2) e não `500` no commit.
- Filhos editados junto com o pai (ex.: `addresses[]` do parceiro) são `@OneToMany(cascade = ALL, orphanRemoval = true)` e vêm no mesmo JSON.
- **Documentos com fluxo** (vendas, compras, OS, títulos, transferências, inventários) usam resources JAX-RS próprios (classe `@Path`) com as **mesmas convenções**: `GET /{r}` (com filtros, `page`/`size`/`sort` e `X-Total-Count`), `GET /{r}/{id}`, `POST`, `PUT`, `DELETE`, `trash`, `restore`, `revisions` e as ações `POST /{r}/{id}/{acao}`.

### 8.2 Erros (`application/problem+json`, RFC 9457)

Os `ExceptionMapper`s de `custom/` (`CustomProblemMapper` para `CustomProblem`, `CustomConstraintViolationMapper` para constraints do banco) convertem as falhas previstas em:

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

Mapeamentos (`CustomProblemMapper`, `CustomConstraintViolationMapper`):
- Todo problem+json leva `requestId`, o mesmo valor do header `X-Request-Id` (§3).
- `CustomProblem(status, code, title, detail, errors)` → problem+json como declarado.
- Bean Validation (`jakarta.validation.ConstraintViolationException`) → `422 validation_error` (caminho da propriedade em `errors`).
- Falha de autenticação → `401` (`unauthorized`, `token_expired`, `token_invalid`); falta de permissão → `403 forbidden`.
- `org.hibernate.exception.ConstraintViolationException` (qualquer constraint do banco: unicidade `23505`, FK `23503`, check `23514`) → **`409` sem corpo**. O cliente não recebe o campo em conflito.
- `POST /{r}/{id}/restore` de um registro que já existe → **`409` sem corpo** (`ClientErrorException`).
- Erros do Jackson (JSON malformado, tipo errado) → `400 bad_request`, com a mensagem do Jackson no `detail`.
- `WebApplicationException` sem corpo (404, 400, 405, 406, 413, 415 do JAX-RS) → problem+json com o código da tabela. Um 404 de conversão de parâmetro do caminho vira `400 bad_request`.
- Qualquer outra exceção → `500 internal_error`, logada com o request id; antes, a cadeia de causas é examinada, para que uma das falhas acima embrulhada (por exemplo, pela transação) receba o tratamento dela.

### 8.3 Rate limit (na CDN)

O rate limit **não é feito pela API**: fica nas regras de rate limiting da CDN que fica na frente do HAProxy. A API não tem Bucket4j, filtro de limite, variáveis `RATE_LIMIT_*` nem headers `RateLimit-*`, e não responde `429`.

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
- Ficam fora das regras: `/q/health/*` (usado pelo HAProxy e pelo docker-compose, que não passam pela CDN) e `OPTIONS`.
- Um `429` é respondido pela CDN, com `Retry-After`, e não segue o formato problem+json da API (§8.2).

**Clientes:** o cliente da API de cada front trata o `429`: não refaz automaticamente `POST/PUT/DELETE`; em `GET`, refaz uma única vez depois de `Retry-After` se for menor que 5 s. Web, admin e mobile mostram a mensagem "Muitas tentativas. Aguarde N segundos." (nas telas de login, com contagem regressiva no botão).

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

O banco guarda **somente a chave** (ex.: `image_path`), nunca a URL completa. `{company_id}` é o id da empresa (o CNPJ).

```
{company_id}/{entidade}/{id_do_registro}/{uuid_v7}.{ext}
{company_id}/{entidade}/{id_do_registro}/{uuid_v7}_thumb.jpg

ex.: 12ABC34501DE35/products/0192f5e0-.../0192f6aa-....jpg
     12ABC34501DE35/service-orders/0192f7.../attachments/0192f7bb-....pdf
     12ABC34501DE35/company/logo/0192f7cc-....png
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

- Tabela `document_sequence (key, prefix, next_value, padding)`, no schema de cada empresa (`V26.10.24.03__stock.sql`; `CustomSequences.next(key)`). Chaves: `sales_order`, `sales_quote`, `purchase_order`, `purchase_receipt`, `service_order`, `financial_title`, `stock_transfer`, `inventory_count`.
- Obtém o número dentro da mesma transação com lock pessimista: `DocumentSequence.find("key", key).withLock(LockModeType.PESSIMISTIC_WRITE).firstResult()`, incrementa e grava (o lock de linha evita duplicidade).
- Formato exibido: `prefix + zero-padding` (ex.: `OS-000123`). Coluna `number` guarda o inteiro; `code` guarda o formatado.
- Configurável por tenant em Configurações (prefixo e próximo número, nunca menor que o último usado).

## 11. Seed do tenant (no signup)

Parte já existe: a migration de `db/tenant` (`V26.10.24.02__registers.sql`) cria, em todo schema de empresa, as unidades, a conta `Caixa da loja`, as formas e condições de pagamento e o plano de contas abaixo (com `is_system = true`, que não podem ser excluídas), além dos perfis de sistema. Os itens marcados **(previsto)** dependem de tabelas ainda não criadas:

- Roles de sistema: `owner`, `admin`, `manager`, `seller`, `technician`, `stock_keeper`, `finance` com as permissões padrão (arquivo 04).
- Loja `MATRIZ` com o CNPJ da empresa, criada só se a empresa não tiver loja, e depósito `Principal` (`D01`, `is_default = true`) em toda loja sem depósito (`V26.10.24.03__stock.sql`). `is_headquarters` e os demais dados da loja seguem previstos.
- Unidades: `UN` (Unidade), `KG` (Quilograma, 3 casas), `G`, `L` (Litro, 3 casas), `ML`, `M` (Metro, 2 casas), `M2`, `CX` (Caixa), `PC` (Peça), `PAR`, `HR` (Hora — serviços).
- Contas financeiras `Caixa da loja` (tipo `cash`) e, na F6 (`V26.10.24.04__sales_finance.sql`), `Conta bancária` (`checking`) e `Cartões a receber` (`card_receivables`), onde caem PIX e transferência, e os cartões de débito e crédito.
- Formas de pagamento: Dinheiro (com troco, na conta `Caixa da loja`), PIX, Cartão de débito (D+1), Cartão de crédito (D+30, até 12x), Boleto, Transferência, Crediário (prazo, até 12x); boleto e crediário geram conta a receber. Taxas zeradas: a empresa ajusta.
- Condições de pagamento: À vista; 30 dias; 30/60; 30/60/90.
- Plano de contas padrão, com as raízes `1 Receitas` e `2 Despesas` (receitas: 1.01 Vendas de mercadorias, 1.02 Prestação de serviços, 1.03 Outras receitas; despesas: 2.01 Compras de mercadorias, 2.02 Fornecedores, Salários, Pró-labore, Aluguel, Energia, Água, Internet/Telefone, Impostos (DAS), Tarifas bancárias, Taxas de cartão, Marketing, Manutenção, 2.14 Outras despesas), com o grupo da DRE de cada uma.
- Sequências de documentos com `next_value = 1` e prefixos: `PV-` (pedido de venda), `ORC-`, `PC-`, `REC-`, `OS-`, `TIT-`, `TRF-`, `INV-`.
- **(previsto)** Configurações (`companies.settings`): `{ "allowNegativeStock": false, "requireCashSession": true, "maxDiscountPercentWithoutApproval": "10", "defaultWarrantyDays": 90, "quoteValidityDays": 15 }`.

## 12. Tarefas em segundo plano

`quarkus-scheduler` com `@Scheduled(..., concurrentExecution = SKIP)` + `@RunOnVirtualThread`. Com várias réplicas, cada execução pega `pg_try_advisory_xact_lock(<id do job>)` e sai se não conseguir (hoje: `send_mail` = 1001, `expire_tokens` = 1002, em `MailWorker`; `expire_quotes` = 1101, em `QuoteExpiry`). Jobs por tenant entram em cada empresa com `CustomTenantContext.inCompany`. `JOBS_ENABLED=false` desliga todos (testes).

| Job | Frequência | Ação |
|-----|-----------|------|
| `expire_tokens` | 1 h | apaga refresh/reset/convites expirados há mais de 7 dias |
| `mark_overdue_installments` | — | **não existe:** a parcela vencida não muda de status; `overdue` é calculado na leitura (`overdue: true`, filtro `overdue=true`) |
| `expire_quotes` | 1 h | orçamentos com `valid_until` antes de hoje → `expired`, em todas as empresas, por `UPDATE` direto (sem revisão) |
| `orphan_files` | diário | §9.5 |
| `send_mail` | 10 s | envia o `email_outbox` pendente; uma falha é tentada de novo depois de 1, 2, 3 e 4 min, e na 5ª vira `failed` |

E-mails são gravados em `email_outbox` na transação de negócio e enviados pelo worker (job em virtual thread) com o `Mailer` bloqueante do `quarkus-mailer` (garante envio mesmo se o SMTP falhar no momento).

## 13. Observabilidade

- **Health** (SmallRye Health), nos caminhos padrão do Quarkus: `GET /q/health`, `GET /q/health/live` e `GET /q/health/ready`. Não há `/health/*` sem o `/q`.
  - O ready traz só o check automático do datasource (banco). **Não** há check do storage.
  - O healthcheck do docker-compose (`/q/health` nas portas 8401 e 8402) e o check do HAProxy (`GET /q/health`, `haproxy.cfg`) usam esses caminhos.
- **Logs:** saem no formato texto padrão do Quarkus. Não há log JSON (`quarkus-logging-json` não está no `pom.xml`) nem MDC com `requestId`, `tenantId` e `userId` (previsto). Os erros 500 são logados com o request id.
- **Métricas:** não há `/metrics` nem `/q/metrics` (Micrometer não está no `pom.xml`). Previsto, exposto só na rede interna.

## 14. Testes da API

Implementado (`./mvnw test`, e `./mvnw verify -DskipITs=false` para os `*IT` contra o jar):
- **Integração** (`@QuarkusTest` + RestAssured, Dev Services com PostgreSQL 18, `MemoryStorage`, mailer mock): auth, membros, convites e perfis, CRUD dos cadastros (filtros, ordenação, paginação, lixeira, restauração, revisões, isolamento entre empresas, validação, compressão), problem+json e request id, decimais como string, e os jobs (`MailWorkerTest`, inclusive o advisory lock). Signup com CNPJ numérico e alfanumérico.
- **Contra o pacote** (`*IT`, `@QuarkusIntegrationTest`): as mesmas classes, menos `MailWorkerTest`, contra o jar ou, com `-Dnative`, contra o **binário nativo**, no perfil `test` (`quarkus.test.integration-test-profile=test`).
- **Arquitetura** (`ArchitectureTest`, ArchUnit): sem Mutiny, Hibernate Reactive, cliente PG reativo, `ReactiveMailer` nem `S3AsyncClient` (exceto o `CustomPermissionAugmentor`, cuja API devolve `Uni`); sem `CompletionStage`/`CompletableFuture` como retorno; sem `@NonBlocking`; todo resource com `@Path` em virtual thread (direto ou pelo `CustomBaseResource`); todo `@Scheduled` com `@RunOnVirtualThread`.
- **Cobertura:** relatório do JaCoCo (`quarkus-jacoco`) em `target/jacoco-report`, sem mínimo exigido.

Previsto:
- **Unitários** (JUnit 5): validadores (CPF/CEP), cálculo de custo médio, totais de documentos, máquinas de estado, política de senha.
- **Ponta a ponta:** jornada completa (signup → signin → produtos → compra → venda → conferência do estoque), concorrência e OS, com valores esperados em [09-testes-automatizados-api.md](09-testes-automatizados-api.md).
- **Virtual threads** (`quarkus-junit5-virtual-threads`): `VirtualThreadsTest` com `@ShouldNotPin` nos fluxos principais.
- Cobertura mínima (JaCoCo): 80% nos services e em `custom/`.

## 15. OpenAPI, Scalar UI e Swagger UI

A API publica um contrato **OpenAPI 3.1** gerado do código pelo `quarkus-smallrye-openapi` e duas interfaces para explorar e testar os endpoints: a **Scalar UI**, em dev e em produção, e o **Swagger UI**, só em dev. Os caminhos do contrato e do Swagger UI são os padrão do Quarkus; nenhum `quarkus.smallrye-openapi.path` ou `quarkus.swagger-ui.path` é configurado.

### 15.1 Geração

- O contrato é **gerado a partir do código**, nunca escrito à mão. Os resources usam as anotações MicroProfile OpenAPI `@Tag` (uma por resource, ex.: `Auth (v1)`, `Color (v1)`) e `@Operation` (`summary` e `description`).
- O esquema de segurança `bearer` (JWT) é gerado sozinho pela integração com o SmallRye JWT, e as operações autenticadas recebem o requisito.
- Não há `OASFilter`, `x-permission`, respostas de erro reutilizáveis, `operationId` explícito, exemplos nem `servers` (`quarkus.smallrye-openapi.servers` não é configurado): sem `servers`, as interfaces chamam a API na mesma origem em que foram abertas. As permissões exigidas aparecem só no arquivo 04.

```properties
quarkus.smallrye-openapi.info-version=1.1
quarkus.smallrye-openapi.info-description=API Reference
quarkus.smallrye-openapi.info-contact-name=decisao.net
quarkus.smallrye-openapi.info-contact-url=https://decisao.net
quarkus.swagger-ui.theme=outline
quarkus.swagger-ui.title=API Reference
```

### 15.2 Endpoints de documentação

| Rota | Conteúdo | Perfis |
|------|----------|--------|
| `GET /q/openapi` | contrato em YAML (`?format=json` para JSON) | dev, test e prod |
| `GET /docs/` | **Scalar UI** (`META-INF/resources/docs/index.html`, um arquivo estático que lê `/q/openapi`) | dev, test e prod (inclusive no nativo) |
| `GET /q/swagger-ui` | **Swagger UI** | só dev e test (`quarkus.swagger-ui.always-include` não é ligado, então o Swagger UI não entra no build de produção nem no nativo) |

- As rotas são públicas (sem token).
- A Scalar UI carrega o script `@scalar/api-reference` do jsDelivr no navegador, **sem versão fixa** (`https://cdn.jsdelivr.net/npm/@scalar/api-reference`, sempre a última publicada); a API não empacota a biblioteca. Uma versão nova da Scalar pode mudar a página sem nenhum deploy da API.
- **Testar (Scalar em dev ou produção, Swagger UI em dev):** chamar `POST /v1/auth/signin` (ou `/v1/auth/signup`), copiar o `accessToken` e informá-lo como token Bearer (**Authentication** na Scalar, **Authorize** no Swagger UI).

### 15.3 Contrato fora da API

- O contrato não é exportado no build nem versionado no repositório, e o CI não confere mudanças incompatíveis.
- Não há testes de contrato nem validação das respostas contra o contrato.
- Os clientes não geram tipos a partir do contrato: o admin declara os tipos à mão (`admin/src/session.ts`, `admin/src/models.ts`).

## 16. Build nativo

A API **precisa compilar e rodar como executável nativo** (GraalVM/Mandrel para Java 25). A imagem de produção é a nativa.

- Build: `./mvnw package -Dnative -Dquarkus.native.container-build=true` (builder Mandrel em container; não exige GraalVM local). Imagem: `src/main/docker/Dockerfile.native` sobre `ubi-minimal`, com `freetype` e `fontconfig` que o AWT exige no processamento de imagem (DECISIONS). O `Dockerfile.native-micro` existe mas não é usado: a imagem micro não tem essas bibliotecas.
- Regras para manter o build nativo:
  - Só extensões Quarkus/Quarkiverse ou bibliotecas puras Java sem JNI. Nada de bibliotecas com binário nativo (ex.: encoders WebP, Argon2 via JNA).
  - Classes serializadas pelo Jackson fora dos resources (payload do outbox, `settings`, projeções usadas só em código) têm `@RegisterForReflection`.
  - Recursos lidos em runtime entram no binário: `quarkus.native.resources.includes` (templates, fontes, chaves); as migrations entram pelo `quarkus.flyway.locations=db/migration,db/tenant`. Os relatórios são compilados no build (`.jasper`) pela extensão `quarkus-jasperreports`; nada de compilar `.jrxml` em runtime.
  - JasperReports: só fontes embutidas (nunca fontes do sistema, que não existem na imagem micro), `net.sf.jasperreports.awt.ignore.missing.font=false` e expressões em Java simples nos templates (sem Groovy/scripts).
  - BouncyCastle registrado como provider (`quarkus.security.security-providers=BC`); ImageIO via `quarkus-awt`.
  - Sem geração de classes ou proxies em runtime; inicialização estática pesada com `@Startup` em vez de blocos `static`.
- CI (`.github/workflows/api.yml`, um job só, em push na `main`): `./mvnw verify -Dnative` roda os `@QuarkusTest` e o ArchUnit na JVM, gera o binário e roda as classes `*IT` (`@QuarkusIntegrationTest`) contra ele, com Dev Services. Qualquer falha impede o deploy.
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

- Cada relatório é uma subclasse de `Report` em `report/` (`PriceListReport`, `AbcCurveReport`...) com: `id`, título, descrição, nome do arquivo, permissão, orientação, parâmetros e colunas (que alimentam o catálogo `GET /reports`) e `query(context)`. O catálogo é a lista `Reports.ALL`, na ordem do arquivo 04 §12.2.
- **Colunas:** cada uma tem chave (campo do template), rótulo (CSV e telas), tipo (`text`, `money`, `quantity`, `percent`, `integer`, `date`, `datetime`) e se é somada (subtotal por grupo e total). A consulta devolve as colunas visíveis: sem `products.view_cost`, as de custo e margem saem do JSON e do CSV e o template as esconde (parâmetro `HIDDEN`). Relatórios agrupados trazem a chave `group` em cada linha.
- **A consulta é a mesma para os três formatos**: o PDF mostra exatamente as linhas e os totais do JSON.
- **O JasperReports nunca recebe conexão JDBC.** Os dados entram como `JRMapCollectionDataSource` (lista de mapas, sem reflexão), produzidos por consultas Panache/HQL ou SQL nativo na sessão do schema da empresa (§6). Assim, nenhum template consegue ler dados de outra empresa.
- Valores calculados (totais, % da curva ABC, classes) são calculados no Java e passados prontos; o template só formata e soma por grupo.

### 17.2 Templates

```
src/main/jasperreports/
├── _styles.jrtx              # estilos comuns: fonte, tamanhos, cores, cabeçalho das colunas, totais
├── _header.jrxml             # subrelatório (retrato): logo, nome fantasia, CNPJ formatado, título, filtros aplicados
├── _header_landscape.jrxml   # o mesmo, na largura da paisagem
├── price-list.jrxml
├── stock-position.jrxml
├── abc-curve.jrxml
└── ...                       # um .jrxml por relatório, com o mesmo nome do id
```

- Editados no Jaspersoft Studio (formato do JasperReports 7) e versionados como `.jrxml`; compilados no build (`.jasper`). Um template que não compila quebra o build.
- Todos seguem o mesmo esqueleto: cabeçalho da página (subrelatório), cabeçalho das colunas repetido, linhas zebradas, grupo com subtotal (quando agrupado), total geral, mensagem de vazio, notas (`NOTES_TEXT`, linhas que o relatório calcula, como o resumo por classe da curva ABC) e rodapé ("Emitido em … por …" e "Página X de Y") em cada template, sem subrelatório (o total de páginas precisa do relatório principal).
- **Parâmetros comuns** passados a todo relatório: `COMPANY_NAME`, `COMPANY_CNPJ` (formatado), `COMPANY_LOGO` (bytes do logo, lidos do storage; ausente → só o nome), `REPORT_TITLE`, `FILTERS_TEXT` (filtros em texto, ex.: "Período: 01/07/2026 a 30/09/2026 · Critério: faturamento"), `GENERATED_AT` (no fuso da empresa), `GENERATED_BY`, `NOTES_TEXT`, `HIDDEN`, `REPORT_LOCALE = pt_BR`, `REPORT_TIME_ZONE` = `America/Sao_Paulo` (`Finance.ZONE`; `companies.timezone` não existe ainda).
- **Datas e instantes:** o renderizador converte `Instant` para a hora local do fuso; o template formata `LocalDate`/`LocalDateTime` com `DateTimeFormatter` (Java simples). Booleanos saem como "Sim"/"Não".
- **Formatação pt-BR:** moeda `R$ #.##0,00`, quantidade com as casas da unidade, datas `dd/MM/yyyy`, documentos com máscara. Números alinhados à direita.
- Orientação por relatório (retrato ou paisagem, coluna "PDF" da tabela do arquivo 04 §12.2), papel A4, margens de 1,5 cm, cabeçalho de colunas repetido em cada página, totais de grupo e total geral no fim.
- **Fontes embutidas:** DejaVu Sans (regular, negrito, itálico) do `jasperreports-fonts`, que já vem com a extensão e a registra como `pdfEmbedded`; não há arquivos de fonte no projeto. Acentuação correta em qualquer leitor e no binário nativo.
- **Locale no nativo:** `quarkus.locales=pt-BR,en-US`. Sem o pt-BR na lista, o binário nativo não tem os dados do locale e formata `R$ 1,234.50` (a JVM formata certo); o teste de PDF no nativo pega isso.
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
- Geração na virtual thread da requisição (§3.2), com no máximo `REPORT_MAX_CONCURRENT` renderizações simultâneas por instância (semáforo; excedente espera até `REPORT_TIMEOUT_SECONDS` e então responde `503` com `Retry-After`). As rotas `/reports/*` entram na regra `heavy` do rate limit da CDN (§8.3).
- Log `INFO` com relatório, formato, linhas, tempo, tenant e usuário. **Previstas** com a observabilidade (§13): as métricas `report_generation_seconds{report,format}` e `report_rows{report}`.
- A espera pelo semáforo que passa de `REPORT_TIMEOUT_SECONDS` responde `503 service_unavailable` com `Retry-After: 1` (todo problem 503 leva o cabeçalho).

### 17.4 Testes

- `ReportTemplatesTest` (JVM): todo relatório do catálogo tem no template um campo por coluna e um total por coluna somada, e gera PDF com 60 linhas de exemplo e com lista vazia (`%PDF` no início).
- `ReportTest` (e `ReportIT`, no binário nativo): todos os relatórios do catálogo em JSON, CSV e PDF com dados reais; o texto do PDF de `price-list`, `stock-valuation` e `abc-curve`, extraído com PDFBox, contém os valores esperados formatados em pt-BR; visibilidade do vendedor; limite do período; dashboard.
- Teste de isolamento: relatório emitido pelo tenant B não contém dados do tenant A.

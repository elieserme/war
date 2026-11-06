# Decisões de implementação

Decisões tomadas durante a implementação que não estavam na especificação ou que se afastam dela. Cada item cita a seção afetada.

## Estrutura

- **Pastas na raiz** (01 §3): `api/` (API em Go), `admin/` (painel), `frontend/` (web), `app/` (mobile) e `website/`, cada uma um projeto independente. `examples/` guarda exemplos e templates de referência. A pasta `api/` guardou antes a API em Quarkus (até 2026-10-25) e a API em ASP.NET Core (até 2026-10-31), removidas (o código está no histórico do git); a API em Rust ficou em `backend/` de 2026-10-31 a 2026-11-01, foi arquivada em `archive/backend/` e removida, e voltou para `backend/` em 2026-11-04 (só de referência, sem CI), com os seus testes, que são os testes de contrato da API Go. O docker-compose de dev da API fica em `api/docker-compose.yml` (PostgreSQL 18 e a API), o de produção em `api/docker-compose.prod.yml`, e o CI em `.github/workflows/api.yml`.

## Troca de stack da API (02)

- **Rust → Go (echo + pgx), em 2026-11-01.** A API foi reimplementada em `api/` com echo, pgx/v5 (`pgxpool`), sqlc, shopspring/decimal e go-playground/validator, com o mesmo contrato (rotas, JSON, problem+json, cabeçalhos de paginação, permissões, revisões, lixeira, relatórios em JSON/CSV/PDF, `seed-demo`) e as mesmas variáveis de ambiente. Os 122 testes de integração da API Rust rodam contra o binário Go (`API_BIN`) e passam; a API Rust foi arquivada em `backend/` (sem CI) e o workflow `backend.yml` deu lugar ao `api.yml`. O que muda (02 §18):
  - **um schema PostgreSQL por empresa** (`t_<cnpj>`), sem `tenant_id`, revendo a decisão de 2026-10-25 abaixo. O custo que ela previa foi evitado assim: as leituras não abrem transação e cada conexão do pool lembra o seu `search_path`, então o `SET` só vai ao banco quando a empresa muda; as escritas abrem a transação com `begin; set local search_path` numa ida só. O PostgreSQL replaneja os prepared statements quando o caminho muda, como previsto;
  - **exclusão das empresas sem uso**: sem nenhum acesso por 90 dias (`TENANT_INACTIVE_DAYS`), a empresa recebe dois avisos por e-mail (14 e 7 dias antes) e é excluída (`drop schema`, as linhas globais dela e os arquivos); os usuários ficam;
  - **diferença de contrato:** um `PUT` com o id de um registro de outra empresa cria um registro novo (`201`) em vez de responder `409`, pois os ids são únicos por schema;
  - **desempenho** (benchmark com 1 CPU e 1 GB por API, o mesmo PostgreSQL e as mesmas cargas): depois do perfil (JSON escrito direto num buffer, leituras sem transação, cache das assinaturas JWT válidas, `GOGC=200` com limite de memória), igual ou acima da API Rust em todos os cenários (leituras ~610 req/s contra ~595, relatórios ~320 contra ~200), com pico de memória maior (~270 MiB contra ~110 MiB) sob signin e carga mista;
  - os dados do banco da API Rust não são migrados: o compose de produção da API Go é outro projeto (`decisao-go`), com volume próprio;
  - **health sem o prefixo `/q`** (2026-11-01): `/health`, `/health/live` e `/health/ready` em vez de `/q/health*`, que vinham da API Quarkus (SmallRye Health) e só se mantinham para não mudar os healthchecks. Como o deploy da API Go já é um stack novo, o prefixo saiu nela, no `HEALTHCHECK` da imagem e nos testes de contrato (e na API Rust arquivada, para os testes seguirem valendo para as duas).
  - **HTTPS e HTTP/2 na própria API** (2026-11-01; 02 §18.4): com `TLS_CERT_FILE` e `TLS_KEY_FILE`, a API serve TLS 1.2+ com HTTP/2 por ALPN e HSTS, e relê o certificado quando os arquivos mudam (a renovação não reinicia a API); sem elas, texto puro com HTTP/1.1 e h2c, para um proxy na frente. Antes o TLS era só do proxy. Feito só com o `net/http` do Go (`http.Protocols`), sem `golang.org/x/net` nem ACME embutido: o certificado vem de fora (certbot com deploy hook, certificado de origem da CDN), o que serve a qualquer CA e mantém a API sem a porta 80.

- **ASP.NET Core → Rust (axum + sqlx), em 2026-10-31.** A API foi reimplementada em `backend/` com axum 0.8, sqlx 0.9 e tokio, com os mesmos modelos, endpoints e contrato JSON (problem+json, cabeçalhos de paginação, permissões, revisões, lixeira, relatórios em JSON/CSV/PDF), os mesmos nomes e padrões das variáveis de ambiente e testes que portam os da API ASP.NET Core. A API ASP.NET Core (`api/`) e o workflow `api.yml` foram removidos no mesmo dia. O que muda está em [Implementação em Rust](#implementação-em-rust-backend); as regras de negócio das seções seguintes continuam valendo, e as decisões de multi-tenant da [implementação em ASP.NET Core](#implementação-em-aspnet-core-removida-em-2026-10-31) também.
- **Quarkus → ASP.NET Core 10, em 2026-10-25.** A API foi reimplementada em `msapi/` (renomeada para `api/` no mesmo dia, quando a API Quarkus foi removida) com ASP.NET Core 10 e EF Core 10, com os mesmos modelos, endpoints e contrato JSON (problem+json, cabeçalhos de paginação, permissões, revisões, lixeira, relatórios em JSON/CSV/PDF). Os 109 testes desta API portam os da API Java. A decisão veio do benchmark das duas APIs com a mesma carga, o mesmo PostgreSQL e 4 núcleos para cada uma:
  - nas leituras, o throughput da ASP.NET Core foi 1,3 a 2 vezes o do Quarkus JVM e o do nativo, com cerca de metade do p99. Nas escritas houve empate, porque o banco é o limite;
  - com o mesmo teto de 512 MB de memória, o Quarkus JVM foi morto pelo OOM killer no meio da carga, o nativo completou mais lento e a ASP.NET Core manteve o desempenho;
  - sob uma rajada de 50 requisições com o pool ainda vazio, o Quarkus travou: o Agroal 3.2 fica em espera ativa (`handlerFromSharedCache`) nas virtual threads, ocupa todos os carriers e impede a I/O das conexões que abririam o pool.

  O que mudou está em [Implementação em ASP.NET Core](#implementação-em-aspnet-core-removida-em-2026-10-31). As decisões próprias do Quarkus estão marcadas com **[Quarkus]**.
- **Rust/Axum → Quarkus (Java 25), em 2026-10-22.** A primeira implementação da API (Rust + Axum + SQLx, com RLS, triggers de auditoria e soft delete) foi substituída por Quarkus. Aquele código não foi reaproveitado: a API Rust de 2026-10-31 (`backend/`, hoje `backend/`) é outra implementação, com `tenant_id` sem RLS, histórico em `audit_record` e exclusão física.
- **Exclusão física + histórico** em vez de soft delete (02 §7), com o Envers no Quarkus e `audit_record` na ASP.NET Core e na Rust. A lixeira lê as revisões de exclusão (com `store-data-at-delete`), e a restauração recria o registro com o mesmo id. Por isso a unicidade de negócio é `UNIQUE` comum.
- **[Quarkus] Virtual threads em vez do modelo reativo do Quarkus** (02 §3.2): código imperativo e bibliotecas bloqueantes, com `@RunOnVirtualThread` nos resources; sem Mutiny, Hibernate Reactive nem clientes reativos.
- **`rev.id` é BIGINT** (`identity`), a única chave não UUID do modelo: o Envers exige número de revisão sequencial (03 §12). Na ASP.NET Core e na Rust, `audit_revision.id` mantém o mesmo tipo.

## Implementação em Rust (`backend/`, arquivada em 2026-11-01)

- **De volta a `backend/`, em 2026-11-04.** A API Rust tinha sido arquivada em `archive/backend/` (2026-11-01) e apagada junto com o Metronic; voltou para `backend/` como estava no arquivo (a versão com `API_BIN`, que roda os testes de contrato contra o binário Go). Continua só de referência: a API atual é a Go (`api/`), e não há CI para a Rust. Uma API Quarkus em `backend/`, começada no mesmo dia para um benchmark contra a Go, foi abandonada antes de qualquer commit.

### Persistência e multi-tenant (02 §6, §7; 03)

- **Banco próprio da API Rust, sem compatibilidade com a Go** (2026-11-05; 02 §6): o que as duas APIs mantêm em comum é o contrato e o comportamento dos endpoints, não o banco nem as estruturas. As migrations da Rust são em Rust (`src/migrations`, `sea-orm-migration`), e o schema saiu das da Go menos o que só a Go usava: `company_deletion`, as colunas de inatividade (`last_access_at`, `inactivity_warnings`, `inactivity_warned_at`), `schema_name`, a função `search_text` com as extensões `unaccent`/`pg_trgm` e os índices GIN. A unicidade de `(title_id, installment_number)` das parcelas, que na Go era `DEFERRABLE`, virou índice comum: o sea-query não gera `DEFERRABLE`, e a renumeração das parcelas passa por números repetidos dentro da transação. O histórico das migrations fica em `public.seaql_migrations` e no `company_migrations` de cada schema. Um banco da Go ou das versões anteriores da Rust não serve: o volume de dev precisa de `docker compose down -v`.
- **Um schema por empresa, como na API Go** (2026-11-05; 02 §6.1): as tabelas de empresa ficam em `t_<cnpj>` sem `tenant_id`, e as globais em `public`. As migrations são as da Go (`backend/migrations/public` e `tenant`, cópias de `api/db/migrations`, e um teste confere que o SQL é o mesmo), aplicadas pelo `sea-orm-migration`: as de `public` com o histórico em `public.schema_migrations`, e as de cada empresa pelo `company.schema_version`, sob o advisory lock `1000`. Assim as duas APIs usam o mesmo banco, os testes de `tests/api/tenancy.rs` passam a valer para as duas, e o `PUT` com o id de outra empresa responde `201` nas duas. A API recusa o banco antigo (com `_sqlx_migrations` e sem `schema_migrations`): não há script para copiar os dados, e o volume de dev precisa de `docker compose down -v`.
- **SeaORM 2 como camada do banco** (2026-11-05; 02 §2): a conexão é um `sea_orm::DatabaseConnection` (`Database::connect` com `ConnectOptions`; o sqlx só existe como driver interno do SeaORM, sem uso direto), e `core/db.rs` dá o schema de cada transação (`Db::begin`/`read`/`global`: `begin` e `set local search_path to "t_x", public`) executadas pelo SeaORM. As leituras também são transações, pois o `search_path` é por transação: custa um `BEGIN` e um `SET LOCAL` a mais por leitura, em troca de nenhuma conexão do pool ficar com o caminho de outra empresa. Uma escrita numa transação de `read` ou `global` precisa de `commit()`: descartada, a transação faz rollback.
- **Entidades geradas e SQL montado pelo sea-query** (2026-11-05; 02 §2): as entidades ficam em `src/entities/global` (as tabelas de `public`) e `src/entities/company` (as de empresa, sem `schema_name`, pois o schema vem do `search_path`), geradas pelo `sea-orm-cli generate entity` a partir de um banco migrado e, desde as migrations em Rust, mantidas à mão junto com elas. As consultas fixas (autenticação, usuários e convites, acessos, e-mails, histórico, numeração dos documentos, seed do signup, e as regras de cadastros, estoque, financeiro, vendas, caixa, compras e OS) usam `Entity::find`, `update_many`, `delete_many` e `insert` com `ActiveModel`; o CRUD genérico (`core/resource.rs`) e os filtros da listagem (`core/filters.rs`) montam `SelectStatement`, `InsertStatement` e `Condition` do sea-query a partir do `Spec`, pois os registros são descritos em tempo de execução. As linhas lidas por um `SelectStatement` vêm do `QueryResult` do SeaORM, por índice (`try_get_by_index`), ou de structs com `FromQueryResult` (`into_model`). `db::exists` lê só uma constante da primeira linha de um `Select` das entidades.
- **Nenhum SQL escrito à mão** (2026-11-05; 02 §2): toda consulta sai das entidades ou do sea-query, sem strings de SQL, `Expr::cust` nem placeholders `$n` (o `db::query`, o `Builder` e o `Sql` dos relatórios foram retirados). Os recursos que pareciam pedir SQL têm equivalente no sea-query: os relatórios, o dashboard e as listagens com joins são `SelectStatement` com `inner_join`/`left_join`, `add_group_by`, `sum`/`count_distinct`, `Expr::case` (no lugar do `filter (where ...)`), `apply_if` para as condições opcionais, `distinct_on` e `order_by_expr_with_nulls`; o kanban das OS usa `expr_window_as` com `WindowStatement` (`row_number`) numa subconsulta; a árvore de categorias é um CTE recursivo (`WithClause`, `CommonTableExpression`, `union`); as subconsultas correlacionadas (início da sessão, lixeira, saldo mínimo) usam `from_as` com alias; os advisory locks, o `set_config` do `search_path` e o `make_interval` do demo são `Func::cust` (só o nome da função). O `seed-demo` move as datas percorrendo as colunas das entidades (`Iterable` e o `ColumnType` de cada uma: `Date` ou `TimestampWithTimeZone`) em vez de ler o `information_schema`. Ficou fora do builder só o que nem o SeaORM nem o sea-query montam: o `CREATE SCHEMA` da empresa (`db::create_schema`, com o nome validado por `schema_of`) e, nos testes, o `CREATE ROLE`/`CREATE DATABASE` do banco de cada execução. Duas consequências: o `collate "C"` da lista de preços virou uma ordenação em Rust (por bytes, o mesmo resultado), e a violação de check e de not-null é reconhecida pela mensagem do PostgreSQL (o `sql_err()` do SeaORM só classifica unicidade e chave estrangeira).
- **sqlx com SQL escrito à mão, sem ORM** (até 2026-11-05, substituído pelas entidades e pelo sea-query; acima). O CRUD dos cadastros e documentos é genérico, a partir da descrição dos campos de cada registro (`Spec`, `core/model.rs`, e `core/resource.rs`, o equivalente ao `Resource<T>`/`CustomBaseResource`); as regras ficam nos ganchos (`Hooks`) e nos services.
- **O isolamento entre empresas era explícito no SQL** (até 2026-11-05, substituído pelo schema por empresa): sem um query filter de ORM, toda consulta a tabela de empresa leva `tenant_id = $n` com a empresa do token, e a execução dos relatórios recusa um SQL sem `tenant_id = $1`. As FKs compostas com `tenant_id` (decisão da ASP.NET Core, abaixo) são a segunda barreira no banco, e os testes de `tests/api/tenancy.rs` conferem as duas.
- **Migrations SQL escritas à mão** (até 2026-11-05, substituídas pelas da Go; `backend/migrations/0001_core.sql` … `0007_service.sql`), embutidas no binário (`sqlx::migrate!`) e aplicadas no start; histórico em `_sqlx_migrations`. Elas já nascem com as FKs compostas, as chaves `ak_<tabela>_tenant_id_id` e os `CHECK` dos enums e faixas (`ck_<tabela>_<coluna>`), sem RLS. Depois das migrations, a API sincroniza a tabela `permission` com o catálogo do código (`auth/catalog.rs`), no lugar da migration `TenantSecurity`.
- **Transação da requisição com o histórico** (`Tx`, `core/audit.rs`): a transação do sqlx, a empresa, o usuário e a revisão, criada na primeira gravação auditada. Os dados do seed do signup são gravados com o histórico desligado, como antes.
- **Banco próprio em produção:** o compose de produção (`name: decisao-rust`, PostgreSQL em `127.0.0.1:5433`, API em `8081`) foi feito para rodar no mesmo servidor que a API ASP.NET Core, com volume e portas próprios. Os valores ficaram como padrão, para não trocar o volume do banco em uso.

### HTTP e execução (02 §3)

- **axum + tower-http:** CORS, `DefaultBodyLimit` (`MAX_BODY_BYTES`) e captura de panic, que responde `500 internal_error` em vez de derrubar a conexão. A compressão gzip e br do `tower-http` saiu em 2026-11-05 (abaixo).
- **HAProxy na frente, a API só com HTTP/1.1 sem compressão** (2026-11-05; 02 §3, §8.3): o TLS com HTTP/2, o gzip, o HSTS e o rate limit por endereço ficam no HAProxy dos composes de dev e de produção (`docker/haproxy.cfg`), e a API não publica porta. Assim a API gasta a CPU dela só com as requisições: comprimir e cifrar ficam no proxy, que pode rodar com outro limite de CPU, e o rate limit barra o excesso antes de ele ocupar uma tarefa ou uma conexão do banco. O HTTP/2 nunca esteve ligado na API (o `axum` sem a feature `http2`); a compressão do `tower-http` saiu. O 429 é um problem+json do próprio proxy, com `Retry-After`. Em produção o HTTP puro redireciona para o HTTPS; em dev ele também serve a API, para o proxy do Vite.
- **Página HTML do 404 também na Rust** (2026-11-05; 02 §8.2): a mesma `notfound.html` da API Go, servida pelo fallback a um navegador; os clientes da API continuam com problem+json. O helper `send` dos testes passou a respeitar um `Accept` do teste (antes mandava sempre `application/json`, e o primeiro valor é o que vale).
- **Cada requisição numa tarefa própria** (`http::detached`): uma requisição cancelada pelo cliente vai até o fim, em vez de ser derrubada no meio de uma consulta. Derrubada, ela fecharia a conexão do banco, e reabrir conexões sob carga atrasa as requisições que esperam o pool.
- **Desligamento gracioso:** o `SIGTERM` espera as requisições em andamento (`stop_grace_period: 30s` no compose).
- **`X-Forwarded-*`:** o `Location` e o `Link` usam `X-Forwarded-Proto`/`X-Forwarded-Host`, e o IP gravado nas sessões é o primeiro de `X-Forwarded-For` (na ASP.NET Core, o `ForwardedHeaders` estava desligado).
- **`DATABASE_URL`** aceita uma URL `postgres://` ou a forma `Host=...;Port=...;Database=...;Username=...;Password=...` da ASP.NET Core, então o `.env` de antes vale sem mudança.
- **Jobs** em duas tarefas do tokio (e-mails a cada 10 s; limpeza e expiração de orçamentos de hora em hora), com os mesmos advisory locks (1001, 1002 e o da expiração).
- **Logs** com `tracing`, nível por `RUST_LOG`.

### Bibliotecas, documentação, relatórios e testes (02 §1, §15–§17; 09)

- **PDF sem biblioteca** (`reports/pdf.rs`): o mesmo layout do QuestPDF (colunas, formatos, cabeçalho, subtotais, totais, notas, mensagem de vazio, "Página X de Y"), em A4, escrito direto em PDF com a Helvetica padrão (WinAnsi) e as larguras dos glifos no código. Nada é embutido, a imagem não precisa de fontes e a acentuação do português sai correta; um caractere fora do WinAnsi vira um próximo ou `?`.
- **OpenAPI montado pela API** (`core/openapi.rs`): o CRUD de cada `Spec` é descrito pelos campos, e as demais rotas à mão no mesmo arquivo; `tests/api/docs.rs` confere o documento. A **Scalar UI** em `/docs` é uma página que carrega `@scalar/api-reference` do jsDelivr com versão fixa (na ASP.NET Core, vinha no pacote NuGet).
- **S3 com `rusty-s3` + `reqwest`**, por URLs pré-assinadas com `UNSIGNED-PAYLOAD` e corpo simples, que RustFS, MinIO, R2 e AWS aceitam; sem o AWS SDK.
- **E-mail com `lettre`**, imagens com `image`, JWT com `jsonwebtoken`, Argon2id com `argon2` (mesmos parâmetros) e bcrypt aceito e trocado no signin, caches com `moka`.
- **Imagem** de dois estágios: `rust:slim-trixie` para o build e `debian:trixie-slim` (com `ca-certificates` e `curl`) para a execução, usuário `app` (uid 1654, o mesmo da imagem .NET, então as permissões da pasta `jwt/` valem). Tag no Docker Hub: `<DOCKER_USER>/backend:latest` e `:<sha>`, publicada pelo `backend.yml` só a partir da `main`.
- **Testes:** `cargo test`; cada teste sobe a API numa porta livre e a chama por HTTP, sobre um PostgreSQL 18 próprio da execução (binários do embedded-postgres, ou `TEST_DATABASE_ADMIN_URL`) e com um papel sem superusuário. No CI: `cargo fmt --check`, `cargo clippy -D warnings` e `cargo test --locked`.

### Correspondência de nomes

As seções seguintes citam as classes da API Java e da ASP.NET Core. Nesta API:

| Java (Quarkus) | C# (ASP.NET Core) | Rust (`backend/src/`) |
|---|---|---|
| `CustomBaseResource` | `Resource<T>` | `Spec` + `core/resource.rs` (`resource::routes`, `Hooks`) |
| `CustomDocumentResource` | `DocumentResource<T>` | `core/document.rs` |
| `CustomTenantContext.inCompany` | `Tenancy.InCompany` | a empresa passada ao `Tx` e ao SQL |
| `CustomPermissions.require`, `CustomAccess`, `CustomPermissionAugmentor` | `Current.Can`, `Access`, `Accesses` | `Caller::require`/`can`, `Access`, `Accesses` (`core/access.rs`) |
| `CustomProblem`, `CustomProblemMapper` | `Problem`, `ProblemMiddleware` | `Problem`, `ApiError` (`core/problem.rs`), `http::requests` |
| `MailWorker` | `MailWorker` | `core/mail.rs`, `core/jobs.rs` |
| `QuoteExpiry` | `QuoteExpiry` | `sales::expire_quotes` |
| `ImageProcessor` | `ImageProcessor` | `core/images.rs` |
| `StockService.move` | `StockService` | `stock/service.rs` |
| `Finance.post` | `FinanceService` | `finance/service.rs` |
| `Sales`, `Charges` | `SalesService`, `Charges` | `sales/mod.rs`, `sales/charges.rs` |
| `UtilStubs` (testes) | `LookupStubs` (testes) | `stubs` em `tests/support/mod.rs` |
| `Cnpj.java` | `Core/Documents.cs` | `core/documents.rs` |

## Implementação em ASP.NET Core (removida em 2026-10-31)

A API ficou em `api/` de 2026-10-25 a 2026-10-31; o código está no histórico do git. As decisões de multi-tenant abaixo continuam valendo na API Rust; as de persistência, execução e bibliotecas eram só desta implementação.

### Multi-tenant com `tenant_id` (02 §6)

- **Um banco e um schema para todas as empresas**, em vez de um schema por empresa. Toda tabela de empresa tem `tenant_id` (o id da empresa, CNPJ ou CPF), e toda chave única começa por ele (`UNIQUE (tenant_id, sku)`). As tabelas globais são as mesmas de antes (`company`, `custom_user`, `permission`, `user_company`, `refresh_token`, `password_reset_token`, `invitation`, `email_outbox`).
- **O isolamento é da API:** o `AppDb` aplica um `HasQueryFilter` `tenant_id = <tid do token>` em toda entidade `ITenantEntity` (inclusive sobre o `FromSql`), e o `SaveChanges` grava a coluna. O SQL escrito à mão compara `tenant_id` sozinho: os relatórios (`Sql.Rows` recusa a consulta sem `@tenant`), `AppDb.Lock`, `AppDb.NextNumber`, o caixa aberto da venda e o job `QuoteExpiry`. `Tenancy.InCompany` troca a empresa do filtro no signup e no aceite de convite, na mesma transação, então não há mais compensação entre duas transações.
- **Sem row level security.** A primeira versão tinha RLS no PostgreSQL como segunda barreira (`set_config('app.tenant_id')` em cada conexão e uma policy por tabela). A migration `RemoveRowLevelSecurity` a retirou: no benchmark, o RLS triplicava a CPU do banco, e a ASP.NET Core ficava 3 vezes mais lenta que o Quarkus no dashboard. O `TenantIsolationTest` cobre o que a policy cobria.
- **`PUT /{r}/{id}` com o id de um registro de outra empresa responde `409`.** O id é a chave primária da tabela compartilhada; no Quarkus, cada schema tinha a sua tabela, e o `PUT` criava um segundo registro (`201`). O registro da outra empresa não é alterado em nenhum dos dois.
- **O usuário do banco é um papel comum**, dono do database. Ele não precisa mais criar schemas.

- **FKs compostas com `tenant_id`** (migration `TenantForeignKeys`, 2026-10-25): como os ids são globais, uma FK só pelo `id` deixava o banco aceitar uma referência ao registro de outra empresa, e o isolamento dependia de cada resource conferir as referências. Agora as 80 FKs entre tabelas de empresa são `(tenant_id, coluna) → (tenant_id, id)`, com o mesmo nome e a mesma ação de exclusão, sobre uma chave única `(tenant_id, id)` em 26 tabelas. O SQL lê o catálogo (`Core/TenantKeys.cs`), e o EF continua mapeando as relações pelo `id`, então o modelo e o snapshot não mudaram. Toda migration que criar tabela de empresa termina com `TenantKeys.Apply`, e um teste falha se alguma FK ficar sem `tenant_id`. Custo: um índice único a mais por tabela referenciada (não medido no benchmark).

- **Mantido o `tenant_id` em vez de um schema por empresa** (2026-10-25; revisto na API Go em 2026-11-01: um schema por empresa, ver [Troca de stack da API](#troca-de-stack-da-api-02)). Avaliado: um schema por empresa exigiria `SET search_path` a cada requisição, que é uma ida a mais ao banco; os prepared statements do Npgsql seriam replanejados a cada troca de schema na conexão (o PostgreSQL refaz o plano quando o `search_path` muda), o que desfaz o ganho do auto-prepare; e o catálogo cresceria com o número de empresas (cerca de 54 tabelas e 150 índices por empresa), aumentando a memória de cada backend, o autovacuum, o tempo das migrations e os jobs que percorrem empresas. Estimativa, não medida: de −10 a −30% de vazão nas leituras curtas. O único ganho relevante seriam estatísticas do planner por empresa quando o volume entre elas é muito desigual. Se aparecer uma empresa muito maior que as outras, a saída prevista é **híbrida**: um banco próprio para ela, com a mesma estrutura de `tenant_id`, escolhido por uma connection string por empresa.

- **`CHECK` dos enums e das faixas no modelo do EF** (migration `EnumChecks`, 2026-10-25): os 49 `CHECK`s que as migrations Flyway tinham e a `Initial` não trouxe (valores de cada enum, `quantity > 0`, `amount > 0`, `origin between 0 and 8`, `is_customer or is_supplier`, depósitos diferentes) ficam em `Core/Checks.cs`, aplicados com `HasCheckConstraint` no `OnModelCreating`. Assim estão no snapshot e o EF os mantém nas próximas migrations. Os nomes seguem `ck_<tabela>_<coluna>`. O `ChecksTest` confere que cada `CHECK` de enum aceita exatamente os valores de `Util/Enums.cs` (`/v1/enums`); um valor novo de enum muda os dois juntos. Uma violação responde `409` sem corpo, como as outras constraints (02 §8.2).
- **Limite do corpo** (`MAX_BODY_BYTES`, padrão 11 MB, 2026-10-25): middleware `UseBodyLimit` (`Core/Http.cs`), que recusa o `Content-Length` grande antes de ler e ajusta o `MaxRequestBodySize` do Kestrel para corpos chunked. O padrão do Kestrel (cerca de 28,6 MB) valia antes.

### Persistência, histórico e execução (02 §3.2, §7; 03)

- **EF Core 10 code first** com Npgsql: o modelo C# é a fonte de verdade, e as migrations (`Migrations/`, histórico em `__ef_migrations_history`) rodam no start (`MIGRATE_AT_START=true`). `Initial` cria as 54 tabelas; `TenantSecurity` traz o catálogo de permissões.
- **Histórico em duas tabelas**, no lugar das `<tabela>_rev` do Envers: `audit_revision` (uma linha por transação: usuário, data, empresa) e `audit_record` (o registro inteiro em JSON depois de cada criação, alteração ou exclusão, com os filhos). `/revisions`, `/trash` e `/restore` respondem como antes.
- **`async/await`** no lugar das virtual threads, sem nenhuma configuração.
- **Pool do Npgsql sem `DISCARD ALL` e com prepared statements automáticos** (`NoResetOnClose`, `MaxAutoPrepare=100`, `AutoPrepareMinUsages=5`): o EF devolve a conexão ao pool depois de cada consulta, e as conexões não guardam estado de requisição. O pgjdbc do Quarkus já preparava as consultas frequentes depois de 5 usos.
- **Sem cache de segundo nível:** um `GET` sempre lê o banco. As permissões do vínculo continuam num cache de 60 s por réplica (`Accesses`).
- **Jobs** num `BackgroundService` (`Jobs`): e-mails a cada 10 s, limpeza e expiração de orçamentos de hora em hora, cada execução sob um advisory lock, para uma réplica só rodar.

### Produção e dados de demonstração (01 §6; 08 §4)

- **Produção com dois serviços** (`api/docker-compose.prod.yml`, 2026-10-25): o PostgreSQL 18 e uma instância da API (512 MB), sem HAProxy, segunda réplica, pgAdmin nem autoheal. O benchmark mostrou que uma instância .NET dentro de 512 MB atende a carga com folga; `restart: unless-stopped` e o `HEALTHCHECK` da imagem cobrem o reinício. Arquivos num S3 externo; TLS e domínio no proxy/CDN na frente do servidor. Os jobs já usam advisory locks, então uma segunda réplica pode voltar sem mudança de código. A imagem .NET substituiu a Quarkus na mesma tag do Docker Hub (`production:latest`), publicada pelo `api.yml` só a partir da `main`.
- **`seed-demo` pode rodar em produção:** o comando (`dotnet Decisao.Api.dll seed-demo`, ou `docker compose run --rm api seed-demo`) sobe a própria API só no loopback e cria a empresa pelos endpoints, então valem todas as regras (estoque, custo médio, numeração, caixa, títulos). Ele só cria uma empresa nova (recusa CNPJ ou e-mail existentes) e não toca nas outras; os jobs ficam desligados no processo e os e-mails dos usuários demo são apagados do outbox, nunca enviados. As senhas não ficam em arquivo: uma senha aleatória (ou `--password`) é impressa uma vez. As datas de cada operação são levadas ao seu momento dos últimos 90 dias por SQL restrito ao `tenant_id` da empresa demo.

### HTTP, documentação, relatórios e testes (02 §8, §15–§17; 09)

- **Endpoints mínimos (minimal APIs)** registrados no `Program.cs`. Os cadastros são `Resource<T>` (o `CustomBaseResource`), e os documentos numerados são `DocumentResource<T>`.
- **OpenAPI em `/openapi/v1.json`** (`Microsoft.AspNetCore.OpenApi`) e **Scalar UI em `/docs`** (`Scalar.AspNetCore`). Não há Swagger UI. Health continua em `/q/health`, `/q/health/live` e `/q/health/ready`, para os healthchecks e os clientes não mudarem.
- **PDF com QuestPDF** (licença Community) no lugar do JasperReports: as mesmas colunas, formatos (`R$ #,##0.00`, `#,##0.###`), cabeçalho, subtotais, totais, notas, mensagem de vazio e rodapé "Página X de Y". Os layouts ficam em código (`Reports/Report.cs`); não há mais `.jrxml` editáveis.
- **Senhas:** Argon2id com os mesmos parâmetros (Konscious), e bcrypt aceito e trocado no signin (BCrypt.Net).
- **Testes:** xUnit e `WebApplicationFactory`, sobre um PostgreSQL 18 próprio (binários do embedded-postgres) e com um papel sem superusuário. Não há build nativo nem `*IT`: a imagem é `mcr.microsoft.com/dotnet/aspnet:10.0` com `libfontconfig1`.

A correspondência de nomes com a API Rust está em [Correspondência de nomes](#correspondência-de-nomes).


## Implementação em Quarkus (removida em 2026-10-25; o código está no histórico do git)

O que a API Java tinha antes da F4 (esta API tem tudo isso e as fases seguintes): autenticação e conta (`/v1/auth`), membros, convites, perfis e permissões (`/v1/users`, `/v1/users/invitations`, `/v1/roles`, `/v1/permissions`) e os cadastros de exemplo `color`, `brand` (com `models`) e `store`. O restante da especificação está em [Pendente](#pendente).

### [Quarkus] Multi-tenant por schema (02 §6)

Substituído pelo [`tenant_id` da ASP.NET Core](#multi-tenant-com-tenant_id-02-6).

- **Um schema PostgreSQL por empresa**, em vez do discriminador `@TenantId` (02 §6.1): `quarkus.hibernate-orm.multitenant=SCHEMA`. As tabelas de negócio não têm `tenant_id`, e a unicidade de negócio não inclui o tenant (`UNIQUE (name)`). O isolamento vem do `search_path` da conexão: o Quarkus troca o schema (`Connection.setSchema`) ao abrir a sessão do Hibernate, então vale também para SQL nativo e para o `AuditReader`.
- **Tenant = CNPJ ou CPF** (`company.id`, até 14 caracteres alfanuméricos, já preparado para o CNPJ alfanumérico), em vez de um UUID (02 §6, 03 §0). O claim `tid` do JWT leva esse id, e o schema é `tenant_` + o id em minúsculas. `CustomTenantSchemas.schemaOf` valida o id antes de usá-lo como identificador SQL.
- **`public` guarda o que é global**: `company`, `custom_user`, as revisões delas (`company_rev`, `custom_user_rev`), o próprio `rev` e as tabelas de autenticação sem auditoria (`user_company`, `refresh_token`, `password_reset_token`, `invitation`, `email_outbox`, `permission`). Cada schema de empresa tem as tabelas de negócio, as `_rev` delas e um `rev` próprio.
- **`Company` e `User` fixados em `public`** (`@Table(schema)` e `@AuditTable(schema)`), então são lidos do mesmo jeito a partir de qualquer schema.
- **Escrita de `Company` e `User` só a partir de `public`.** O Envers grava a revisão no `rev` do schema da sessão, e `company_rev`/`custom_user_rev` apontam para `public.rev`. Por isso o `CustomTenantResolver` resolve `public` em `/v1/auth/*` mesmo quando a requisição traz um token, e o `CustomPublicSchemaGuard` recusa (`IllegalStateException`) gravar essas entidades a partir de outro schema. Requisições sem token também usam `public`.
- **Flyway em vez de Liquibase** (03): `db/migration` para `public` e `db/tenant` para cada empresa. O `migrate-at-start` do Quarkus fica desligado, porque rodaria as duas pastas em `public`. Na inicialização, `CustomTenantSchemas` migra `public` e depois cada empresa de `public.company`. A falha de uma empresa vai para o log e não impede a API de subir para as outras. As duas pastas ficam em `quarkus.flyway.locations` só para o build nativo coletar os arquivos.
- **Signup cria a empresa e o schema dela** (02 §6.2, §11): responde `409` se a empresa ou o e-mail já existem e migra o schema **antes** de gravar empresa e usuário. Se o Flyway falhar, nada é gravado e o signup pode ser repetido. Se a gravação falhar depois (corrida entre dois signups), o schema vazio fica e é reaproveitado numa nova tentativa. A migração roda fora da transação, porque o Flyway usa conexões próprias.
- **O usuário do banco precisa poder criar schemas** (`CREATE` no database). No docker-compose ele é o dono do database.

### Rate limit e documentação (02 §8.3, §15)

- **Rate limit na CDN, não na API** (02 §8.3): as regras de rate limiting ficam na CDN na frente do servidor, que já conhece o IP real do cliente e conta as requisições de todas as réplicas juntas. A API não tem Bucket4j, variáveis `RATE_LIMIT_*`/`TRUSTED_PROXIES` nem headers `RateLimit-*`; o bloqueio progressivo de conta (02 §5.2) continua na API.
- **[Quarkus] Scalar UI em dev e produção, Swagger UI só em dev** (02 §15.2): a Scalar UI é a página estática `/docs/`, que lê `/q/openapi`; o Swagger UI do Quarkus não entra no build de produção. O contrato não declara `servers`, então as duas interfaces chamam a API na mesma origem.
- **[Quarkus] Cache de segundo nível** em `Company`, `Color`, `Brand` e `Store` (`@Cache(READ_WRITE)`, 02 §7.5), local de cada instância: com duas réplicas, um `GET /{r}/{id}` pode devolver o valor antigo na instância que não fez a alteração.
- **`switch-tenant` abre uma sessão nova e revoga a atual** (02 §5.4), para o refresh token da empresa anterior não continuar valendo.
- **Versão dos termos:** o signup grava `company.terms_version = '1'` até existir versionamento dos termos de uso.

### Endpoints e contrato HTTP (02 §8)

- **[Quarkus] Resources escritos à mão (`CustomBaseResource`)** em vez do REST Data Panache (02 §8.1). O REST Data Panache não copia `@RunOnVirtualThread` para a classe que gera, então os endpoints rodavam no worker pool. Agora todos rodam em virtual threads. `@RunOnVirtualThread` e `@Authenticated` ficam na classe base, porque o Quarkus REST procura as anotações na classe que declara cada método. Os resources de cada entidade definem o `@Path` e o prefixo das permissões (`colors`, `brands`, `stores`, `roles`).
- **Endpoints de cada cadastro:** `GET /`, `GET /count`, `GET /{id}`, `POST /`, `PUT /{id}` (atualiza ou cria com o id do path, mantendo o `createdBy` de quem criou), `DELETE /{id}`, `GET /{id}/revisions`, `GET /trash` e `POST /{id}/restore` (`409` se o registro já existe).
- **Listas:** `page` a partir de 0, `size` (padrão 20), `sort=name,-rgb` e filtros `campo=valor` ou `campo:operador=valor` (`eq`, `ne`, `contains`, `ncontains`, `startswith`, `endswith`, `in`, `null`, `nnull`), só em campos de texto e sem diferenciar maiúsculas. O total vem em `X-Total-Count` e as páginas em `Link` (`first`, `last`, `previous`, `next`), expostos por CORS. Não há `/search`, e `/count` ignora filtros. Campo ou operador inválido responde `400`.
- **Violação de unicidade responde `409`** (`CustomConstraintViolationMapper`): as escritas fazem `flush` dentro do método, para o erro não surgir só no commit (`500`). Esse `409` ainda sai sem corpo.
- **problem+json** (02 §8.2) nos erros de auth, permissão e validação (`CustomProblem`, `CustomProblemMapper`): `type`, `title`, `status`, `code`, `detail` e `errors` por campo. Validação responde `422 validation_error`.

### Autenticação (02 §5)

- **Access token JWT de 15 min** com `sub` (usuário), `upn` (e-mail), `tid` (empresa), `mid` (vínculo), `sid` (sessão), `groups` (códigos dos perfis), `jti` e `aud`. **Refresh token opaco** de 30 dias (32 bytes, guardado como SHA-256) que gira a cada `/auth/refresh`. Reusar um refresh já girado revoga a família inteira (a sessão). No Quarkus, `quarkus.http.auth.proactive=false`, para os `401` passarem pelos mappers.
- **Senhas com Argon2id** (BouncyCastle, m=19456, t=2, p=1, formato PHC). Hashes bcrypt antigos ainda são aceitos e trocados por Argon2id no próximo signin. Política: 8 a 128 caracteres, com letra e número, diferente do e-mail. E-mail desconhecido também calcula um hash, para o tempo de resposta não revelar contas.
- **Bloqueio** depois de 5 senhas erradas, por 15 min (`401 account_locked`).
- **Vínculos na empresa** (no schema dela, no Quarkus): `membership` (com `membership_role` e `membership_store`) e `role`/`role_permission` são auditados pelo Envers como os demais cadastros. `public.user_company` é um índice global dos vínculos, para o signin listar as empresas do usuário sem abrir cada schema. Os dois são gravados juntos pelo `MembershipService`.
- **[Quarkus] Escrita no schema da empresa a partir de `/v1/auth`** (signup, aceite de convite) via `CustomTenantContext.inCompany`, que abre uma transação nova com o schema da empresa. Como as duas transações são separadas, uma falha na parte de `public` apaga o vínculo criado (compensação).
- **Convites globais** em `invitation`, sem `tenant_id`, porque o link é aberto sem token e sem empresa. Só um proprietário convida ou promove outro proprietário, e a empresa nunca fica sem proprietário ativo (`409 last_owner`).
- **Catálogo de permissões semeado por SQL** (`public.permission`) e perfis de sistema (`owner`, `admin`, `manager`, `seller`, `technician`, `stock_keeper`, `finance`) semeados na migration de cada empresa. `owner` recebe todas as permissões em tempo de execução e não pode ser editado; perfis de sistema não podem ser excluídos nem ter o código trocado.
- **Permissões checadas no servidor** (`CustomPermissions.require`). `CustomPermissionAugmentor` carrega perfis, permissões e lojas do vínculo (`CustomAccess`, cache de 60 s por réplica, invalidado em cada escrita de perfil ou vínculo). Por isso uma mudança vale na hora na mesma réplica e em até 60 s nas outras. Vínculo suspenso responde `403 membership_inactive` e tem as sessões daquela empresa revogadas.
- **Lixeira e restauração de perfis** pedem `roles.delete`, e as de membros `users.delete`, porque o catálogo não tem `*.trash` para esses módulos.
- **E-mails pela `email_outbox`**: o `MailWorker` envia a cada 10 s (`FOR UPDATE SKIP LOCKED`, até 5 tentativas com espera crescente) e limpa tokens vencidos de hora em hora. Modelos `welcome`, `invite` e `reset_password` em português. Em dev e teste o mailer é mock e só escreve no log.
- **IP das sessões como texto** (`varchar`), não `inet`.
- **Um usuário por signup**, que cria sempre uma empresa nova. Entrar numa empresa existente é só por convite.

### Arquivos e imagens (02 §9)

- **[Quarkus] `quarkus-amazon-s3`** pela BOM da plataforma (`quarkus-amazon-services-bom` 3.36.2, extensão 3.19.0), com `S3Client` síncrono e cliente HTTP `url-connection`. `Storage` tem duas implementações: `S3Storage` e `MemoryStorage` (`STORAGE_BACKEND=memory`). Nesta API, o `S3Storage` usa o AWS SDK (`AWSSDK.S3`) e há o mesmo `MemoryStorage`.
- **[Quarkus] Dev Services com Floci** (`floci/floci`) em vez do LocalStack: desde a 2026.03 o LocalStack exige token de conta, e o Floci é um emulador S3 livre, padrão da extensão. Em dev e teste ele sobe sozinho e cria o bucket (`quarkus.s3.devservices.buckets`). Como um `endpoint-override` desliga o Dev Service, as variáveis `S3_*` só valem no perfil `prod`.
- **Avatar e logo** (`PUT/DELETE /auth/me/avatar`, `PUT/DELETE /companies/current/logo` com `company.update`), multipart com o campo `file`. O `ImageProcessor` segue 02 §9.3 (JPEG, PNG ou WebP pelo conteúdo, até 8000×8000, orientação EXIF, sem metadados, 1600 px e miniatura de 320 px, JPEG 0,82 ou PNG com transparência). As respostas trazem `avatarUrl`/`avatarThumbUrl` e `logoUrl`/`logoThumbUrl`.
- **Chave do avatar sem empresa:** `users/{userId}/avatar/{uuid}.{ext}`, porque o usuário é global. O logo segue 02 §9.2: `{companyId}/company/logo/{uuid}.{ext}`. A miniatura é a mesma chave com `_thumb`.
- **Troca de imagem:** envia os objetos novos, grava a chave numa transação e só então apaga os antigos; se a transação falhar, apaga os novos. Uma falha ao apagar fica para a limpeza (02 §9.5), sem falhar a requisição.
- **[Quarkus] `/v1/companies/*` resolve `public`** no `CustomTenantResolver`, como `/v1/auth/*`, porque grava `Company`.
- **Limite do corpo em 11 MB** (`quarkus.http.limits.max-body-size`; nesta API, `MAX_BODY_BYTES` com o `UseBodyLimit`, 02 §3), acima de `MAX_UPLOAD_BYTES` (10 MB) mais o envelope multipart, para o `413` sair em problem+json.
- **[Quarkus] Imagem nativa:** `quarkus-awt` e, no `Dockerfile.native` (ubi-minimal), `freetype` e `fontconfig`, que o AWT exige em tempo de execução.

## Regras herdadas da primeira implementação

- `sales_orders` é único por `(tenant_id, code)`: orçamentos (`ORC-`) e vendas (`PV-`) usam sequências próprias.
- Coluna `service_order_items.reserved_quantity`, para liberar a reserva de estoque da OS com exatidão.
- **Token de aprovação de desconto** com audiência JWT própria (`erp-approval`): ele não pode ser usado como access token.
- **Link de redefinição de senha:** `${WEB_URL}/auth/change-password?token=…` (06).
- **Valor por extenso:** "dois mil e quinhentos", "dois mil trezentos e cinquenta" (o "e" só entra antes do último grupo quando ele é menor que 100 ou é uma centena exata, sem vírgula entre os grupos).

## Painel administrativo (05)

- **MUI 6 em vez de MUI ≥ 7** (§2), por decisão do dono do projeto: o `@refinedev/mui` 8 ainda depende do MUI 6 e do MUI X 8. Por isso o layout usa `Grid2` com a prop `size`, e os campos usam `slotProps.input`/`slotProps.htmlInput`. A migração para o MUI 7 fica para quando o refine suportar.
- **Projeto em `admin/`**, independente, com **npm** (`package-lock.json`), conforme 01 §3. O cliente da API (`src/api`) e as funções compartilhadas (`src/shared`: documentos BR, formatação, schemas zod) ficam dentro do painel. Os tipos de `src/api/schema.d.ts` são gerados do `api/openapi/openapi.json` (`npm run gen:api`), e o CI confere se estão atualizados. O data provider (`src/dataProvider.ts`) segue o contrato de listas da API: paginação, ordenação e filtros no servidor, total lido de `X-Total-Count` (05 §5).
- **Sessões do usuário** (listar e encerrar) ficam na página **Meu perfil**, na aba Sessões, junto com os dados pessoais e a troca de senha.
- **Excluir** usa o `DeleteButton` do refine com confirmação simples. O motivo da exclusão não é pedido (a API não recebe motivo), e o bloqueio por vínculo aparece com o `detail` do erro `409` da API.
- **Filtros de coluna do DataGrid ligados nas colunas de texto:** os operadores do DataGrid são os mesmos que a API aceita. Colunas que são listas (os modelos de uma marca) não filtram nem ordenam.
- **Convites sem ordenação:** `GET /users/invitations` não aceita `sort`, então a lista sai na ordem da API.
- **`409 duplicate` com `field`** é mostrado no próprio campo ("Já existe um registro com este valor."), e o formulário rola até o primeiro erro, inclusive em outra aba (a aba com erro ganha um marcador).
- **Renovação de token resiliente:** um `429` no `/auth/refresh` espera o `Retry-After` (até 10 s) e tenta de novo uma vez. Falhas transitórias (rede, `5xx`, `429` persistente) mandam o usuário ao login sem revogar o refresh token. Só `401`/`403` encerram a sessão.
- **Cidade com IBGE indisponível:** se `/utils/ibge/cities` falhar (por exemplo, com `EXTERNAL_LOOKUPS_ENABLED=false`), o campo cidade aceita texto livre e o código IBGE fica vazio.
- **Saldo inicial da conta financeira** fica editável enquanto a conta não tem lançamentos (consulta `GET /financial-transactions?accountId=`).
- **Páginas carregadas sob demanda** (`React.lazy` por módulo). O chunk inicial (refine, MUI e layout) tem cerca de 400 kB gzip, e o DataGrid e os formulários são baixados na primeira visita.

## Cadastros da F4 (03 §4, §5, §8, §10; 04 §5, §8, §10)

- **Um pacote por cadastro** (`partner`, `unit`, `category`, `product`, `payment`, `finance`), como `brand`, `color` e `store`, todos sobre o `CustomBaseResource`. As tabelas ficam no singular (03 §0) e as referências são colunas de id (`unitId`, `categoryId`), não relações JPA: o JSON continua com ids, e a existência é checada no `validate` (`422` com o campo) e garantida pela FK (`409` na exclusão de um registro em uso).
- **Filtros por tipo no `CustomBaseResource`:** além dos de texto, booleanos, UUID, números e datas, com `gt/gte/lt/lte`, e a busca `q` em `searchFields()`. A sintaxe é a dos demais operadores (`salePrice:gte=10`), e não `salePrice.gte` como estava no 04.
- **Campos escondidos por permissão** com o gancho `present(entity)`, chamado com o registro desligado da sessão (as coleções são carregadas antes), no lugar de um `@RequiresPermission` no serializador: `costPrice`/`averageCost` voltam `null` sem `products.view_cost`, e o `PUT` de quem não tem a permissão mantém o custo gravado.
- **Somente leitura na API:** `averageCost` (estoque, F5), `currentBalance` (transações, F6; até lá acompanha o `openingBalance`), `isSystem` do plano de contas e os caminhos de imagem (só pelos endpoints de imagem).
- **Galeria do produto** em `product_image`, fora do JSON do produto: `GET/POST /products/{id}/images`, `DELETE /{imageId}`, `PUT /images/order`. Excluir o produto exclui a galeria, mas os arquivos ficam no storage para a restauração devolver a imagem principal; a limpeza de órfãos (02 §9.5) segue pendente.
- **Reajuste em lote:** `fixed` soma o valor ao preço (pode ser negativo), `percent` multiplica; 2 casas HALF_UP; um preço negativo recusa o lote inteiro.
- **Seed do tenant** (na migration de `db/tenant` no Quarkus; no `Auth/Seeder.cs`, durante o signup, nesta API), como os perfis: unidades, conta `Caixa da loja`, 7 formas de pagamento (taxas zeradas), 4 condições e o plano de contas com raízes `1 Receitas` e `2 Despesas` (`is_system`, que não podem ser excluídas). Empresas já existentes recebem o seed ao migrar.
- **Sem `citext`:** e-mails em minúsculas pela entidade. (Até 2026-11-02 também sem `pg_trgm` e `unaccent`, com a busca `q` diferenciando acentos; ver "Desempenho e usabilidade".)
- **Consultas externas (`/utils`):** BrasilAPI para CEP, CNPJ e bancos; ViaCEP só como reserva do CEP; municípios direto da API de localidades do IBGE (a de municípios da BrasilAPI respondeu vazio no teste). As respostas são normalizadas para os nomes de campo da API (`zipCode`, `cityIbgeCode`, …). CEP e CNPJ são públicos, por causa do signup. Nos testes, `UtilStubs` (`LookupStubs` nesta API) faz o papel dos serviços, apontado pelos URLs do perfil `%test`.
- **[Quarkus] Relatórios (F10) com `quarkus-jasperreports`**, a extensão do Quarkiverse que compila os `.jrxml` no build e suporta o binário nativo (decisão do dono do projeto).

## Estoque e compras da F5 (03 §6, §7; 04 §6, §7, §11.2, §11.5)

- **Um só caminho para o saldo:** `StockService.move` grava todo `stock_movement` e atualiza `stock_balance` na transação do documento. A linha do saldo é criada com `insert … on conflict do nothing` e travada com `PESSIMISTIC_WRITE`; as linhas vão em ordem de `productId`, para dois documentos não se travarem em ordem trocada. Coberto por um teste de 20 saídas concorrentes sobre um saldo de 10.
- **Estoque negativo bloqueado** (`409 insufficient_stock` com `errors.items[i]`): `settings.allowNegativeStock` ainda não existe (a empresa não tem configurações); só o fechamento do inventário pode deixar o saldo negativo, porque a contagem é a verdade.
- **Documentos numerados** sobre o `CustomDocumentResource`: `number`/`code` vêm de `document_sequence` (lock de linha) no create; `status`, totais e datas são somente leitura; só o rascunho (`open` no inventário) é alterado ou excluído (`409 invalid_status`); as ações (`send`, `complete`, `confirm`, …) travam o documento até o commit.
- **Permissões de transferência e inventário:** uma só por recurso (`stock.transfer`, `stock.inventory`), para o CRUD e as ações, como no catálogo do 04 §2.1.
- **Ajuste manual:** os movimentos de um ajuste compartilham um id (`sourceType = manual`, `sourceId`), que volta na resposta; `loss`/`internal_use` só saem e `initial` só entra; uma entrada sem `unitCost` usa o custo médio do depósito, ou o `costPrice`. Só movimentos manuais são estornados por `/movements/{id}/reverse`, uma vez; os de documentos saem com o cancelamento do documento.
- **Compras sem desconto geral:** o desconto do pedido e do recebimento é a soma dos descontos dos itens. O frete e os outros custos do pedido vão no primeiro recebimento gerado por `/receive`; o rateio é pelo valor do item, e o último item fica com os centavos do arredondamento. Custo da entrada = `(total do item + rateio) / quantidade`, em 4 casas.
- **Cancelar um recebimento confirmado** tira as mercadorias ao custo médio vigente (`409` se já foram usadas) e devolve as quantidades e o status do pedido. Um pedido com recebimento confirmado não é mais cancelado.
- **A chave da NF-e** (44 dígitos) é única entre os recebimentos não cancelados (índice parcial).
- **`generatePayable`** é gravado, mas o título a pagar só nasce com o financeiro (F6).
- **Seed da loja e do depósito:** loja `MATRIZ` com o CNPJ da empresa quando a empresa não tem loja, e depósito padrão `Principal` (`D01`, `D02`, …) para toda loja sem depósito; uma loja nova ganha o seu no `afterCreate`. Excluir a loja exclui os seus depósitos (a FK recusa se houver saldo ou documento).

## Vendas, caixa e financeiro da F6 (03 §8, §10; 04 §8, §10, §11.1, §11.3, §11.6)

- **Um só caminho para o dinheiro:** `Finance.post` grava todo `financial_transaction`, travando a conta (`PESSIMISTIC_WRITE`) e guardando `balance_after`; a correção é sempre um estorno (`reversal_of`), uma vez só.
- **Vencidas calculadas na leitura**, sem o job `mark_overdue_installments`: `overdue` vem no JSON da parcela e é filtro de títulos e parcelas.
- **Parcelas:** o percentual de cada uma é arredondado para baixo e os centavos que sobram vão para a primeira (assim a sobra nunca é negativa).
- **Baixa:** `amount` é o principal (o desconto também abate o principal); juros, multa e desconto ficam na parcela e no lançamento, que o estorno usa para reabrir a parcela.
- **Venda concluída:** cada pagamento vira um título a receber da venda. Crediário e boleto (`generatesReceivable`) ficam em aberto, parcelados por `installments` (mensais a partir de `firstDueDate`, padrão +30 dias) ou pela condição da venda. As demais formas viram um título já baixado na conta da forma (dinheiro na conta da sessão), com vencimento em D+`daysToSettle`. A taxa da operadora é um lançamento `fee` (débito, "Taxas de cartão") na mesma conta, e fica em `feeAmount`.
- **Forma de pagamento sem conta** → `422`. O seed passou a criar `Conta bancária` (PIX, transferência) e `Cartões a receber` (cartões), e liga as formas que estavam sem conta.
- **Desconto geral** em campo próprio (`generalDiscountAmount`), para o `PUT` de uma venda lida não somar o desconto dos itens de novo; o rateio fica em `apportionedDiscount`.
- **Configurações da empresa ainda inexistentes:** valem as constantes `REQUIRE_CASH_SESSION = true`, desconto sem aprovação até 10%, orçamento por 15 dias e cancelamento até 7 dias depois da conclusão (`Sales`), e `ALLOW_NEGATIVE_STOCK = false` (`StockService`).
- **Cancelar venda concluída:** devolve o estoque (`sale_return`, ao custo da saída), estorna as baixas e as taxas imediatas e cancela os títulos; um crediário/boleto já baixado → `409 title_has_settlements`. Da mesma forma, o recebimento de compra cancela o seu título a pagar.
- **Caixa:** esperado = abertura + vendas em dinheiro (líquidas do troco, menos estornos) + suprimentos − sangrias; a diferença no fechamento vira `cash_closing_adjustment`. A venda trava a sessão em modo compartilhado, para o fechamento não correr junto com ela.
- **Orçamentos vencidos** viram `expired` pelo job `QuoteExpiry` (1 h, `UPDATE` direto, sem revisão); antes disso, confirmar ou concluir um orçamento vencido dá `409 quote_expired`.
- **Impressão** (`/sales-orders/{id}/print`): JSON com empresa, loja, cliente, venda, pagamentos e o total por extenso; o PDF é da F10.

## Ordens de serviço da F7 (03 §9; 04 §9, §11.4)

- **Reserva das peças** marcada em `stockReserved`: entra ao ir para `in_progress`, fica em `awaiting_parts`, sai ao concluir (as peças saem do estoque, `service_order`) ou cancelar. Reabrir uma OS concluída devolve as peças (`service_order_return`, ao custo da saída) e reserva de novo; cancelar uma concluída também as devolve.
- **Recusa do orçamento** não muda o status: fica `awaiting_approval` com `approvalStatus = rejected`, e `/complete` conclui com o diagnóstico (a taxa, se houver, é item da OS).
- **O dinheiro da entrega** usa as mesmas regras da venda (`Charges`, extraído de `Sales`); a categoria é "Prestação de serviços" quando os serviços valem ao menos as peças, senão "Vendas de mercadorias" (um título por pagamento, como na venda). Os pagamentos da entrega não são guardados na OS (não há `service_order_payments`): ficam nos títulos.
- **Visibilidade sem `view_all`:** o técnico atribuído e quem abriu a OS. A senha do equipamento só aparece para o técnico atribuído e para `view_all`.
- **Assinaturas** como imagens do storage (`customerSignaturePath`/`technicianSignaturePath`, com a URL no JSON); a assinatura obrigatória na entrega fica para as configurações da empresa.
- **Resumo do parceiro** (`/partners/{id}/summary`), que esperava as vendas e as OS, entrou nesta fase.

## Relatórios e dashboard da F10 (02 §17; 04 §12)

- **[Quarkus] `quarkus-jasperreports` 1.4.3** (JasperReports 7.1) no Quarkus 3.36.2, testada no binário nativo. Dois ajustes para o nativo: o `zstd-jni` (dependência do POI que a extensão traz) fixado em `1.5.7-17`, porque as versões seguintes usam FFM no Java 22+ e o `native-image` falha na análise; e `quarkus.locales=pt-BR,en-US`, sem o qual o nativo formata os valores em inglês.
- **[Quarkus] Templates gerados de um esqueleto comum** (colunas, grupo, totais, notas, rodapé) e versionados como `.jrxml` editáveis; o `ReportTemplatesTest` garante que cada template bate com as colunas do Java. O cabeçalho é um subrelatório em duas larguras (`_header`, `_header_landscape`), porque um subrelatório não acompanha a largura do elemento; o rodapé fica em cada template, porque "Página X de Y" precisa do relatório principal.
- **[Quarkus] Fonte DejaVu Sans do `jasperreports-fonts`**, em vez de arquivos em `src/main/resources/fonts/`.
- **Colunas de custo** ficam fora do JSON e do CSV sem `products.view_cost`; no PDF do Jasper, o template as escondia e deixava o espaço em branco; o QuestPDF e o PDF da API Rust tiram a coluna.
- **Valorização do estoque exige `products.view_cost`**, além de `reports.stock`.
- **Folha de contagem cega:** não imprime a quantidade esperada.
- **Comissão:** o percentual do item da venda; sem ele, o do membro. Técnicos ganham sobre os serviços das OS entregues, com o percentual do membro.
- **DRE por competência pelos títulos**, mais as transações com categoria que não são baixa (manuais e taxas de cartão). Compras de mercadorias (2.01) entram como custo, sem custo das mercadorias vendidas pelo estoque.
- **Fuso** `America/Sao_Paulo` fixo (UTC−3, sem horário de verão desde 2019; `ids::today`, `ids::start_of_day` e `ids::local` na API Rust), até existir `companies.timezone`.
- **Dashboard:** saldos e títulos só para quem tem as permissões de leitura do financeiro; o resto segue a visibilidade das vendas e das OS.

## Desempenho e usabilidade (2026-11-02)

- **Busca sem acento com `search_text = lower(unaccent(v))`**, dos dois lados do `like`, e índices GIN trigram nas colunas pesquisadas das tabelas grandes (02 §8.1, 03 §1). A ordem importa: o banco usa ctype `C`, onde o `lower()` não muda letras acentuadas. Função própria, em vez de `ILIKE` com `f_unaccent`, porque o índice precisa da mesma expressão do `where`.
- **`count(*)` das listas mantido:** com a busca no índice, a contagem filtrada levou 0,6 ms e a sem filtro 29 ms numa tabela de 200 mil linhas. Não compensa uma estimativa nem tirar o total.
- **Página HTML só para o 404 de rota de um navegador** (02 §8.2): os clientes da API continuam com problem+json, e um registro inexistente nunca vira página.
- **Frontend com data router** (`createBrowserRouter` com uma rota `*`), só para o `useBlocker` do aviso de alterações não salvas (06 §10). As rotas continuam em `<Routes>`, sem loaders nem actions.
- **Páginas do frontend sob demanda e chunk `vendor` restrito ao núcleo** (06 §10.1). Um `vendor` com todas as bibliotecas de UI deixou o primeiro carregamento maior que antes, porque trazia o que só algumas páginas usam.
- **Admin: `/auth/me` guardado por 1 minuto** no `authProvider` (05 §6), em vez de `staleTime` nas consultas do refine: o `useGetIdentity` de cada `useCan` refazia a consulta.
- **Admin: guia do detalhe no `#`** (05 §7), gravada com `history.replaceState`. A query string entra na chave da consulta do registro no refine; o `#` não entra.
- **Barras de rolagem só durante a rolagem** nos dois clientes (05 §9, 06 §9): no frontend, um hook por área; no admin, um ouvinte de `scroll` no documento, porque os elementos que rolam são do MUI.
- **Marca:** os arquivos de `docs/branding` são a fonte; os apps guardam cópias em `public/`, com nomes próprios (`media/brand/mark.png` é o `logo4.png`). A cor principal da interface não mudou: o azul-marinho `#223170` só está no `theme-color`, no manifesto e no painel do login do frontend.

## Pendente

- Funcionalidades da especificação ainda sem implementação: faltam `GET/PUT /companies/current` e o restante da empresa, a imagem e os demais campos da loja, anexos (02 §9.4), a limpeza de órfãos do storage (02 §9.5), o health check do storage, as configurações da empresa (`settings`: estoque negativo, caixa obrigatório, limite de desconto), o token de aprovação de desconto, `parse-nfe-xml` (v1.1), recorrência de títulos, conciliação, o faturamento da OS como venda (`salesOrderId`) e, da F10, as métricas dos relatórios, os jobs, e a observabilidade.
- Seed do restante do tenant (configurações): loja Matriz, depósito e sequências já vêm do seed do signup.
- Filtro por loja (`membership_store`) nos dados: as lojas do vínculo já vêm em `/auth/me`, mas nenhum endpoint as usa ainda.
- Migração de dados para a API Rust: o compose de produção dela tem banco e volume próprios (`decisao-rust`), e não há script para copiar os dados do banco da API ASP.NET Core. Os dois esquemas usam `tenant_id` e `audit_record`, mas a cópia precisa ser conferida tabela a tabela antes de usar.
- Migração de dados da API Quarkus (um schema por empresa) para o modelo com `tenant_id`: não há. Um ambiente com dados precisa de um script que copie cada `tenant_<id>` para as tabelas compartilhadas, preenchendo `tenant_id`, e converta as `_rev` em `audit_record`.
